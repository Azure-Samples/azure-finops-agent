using System.Text.Json;
using System.Text.RegularExpressions;
using AzureFinOps.Dashboard.AI.Runtime;
using AzureFinOps.Dashboard.Infrastructure;

namespace AzureFinOps.Dashboard.AI.Tools;

/// <summary>Reads success, freshness and coverage from a tool result's own text, so outcomes and scheduled-run
/// validation rely on what the source returned rather than on what the model claims.</summary>
internal static partial class EvidenceInspector
{
    internal static readonly HashSet<string> EvidenceTools = ["QueryAzure", "QueryUploadedFile"];

    [GeneratedRegex(@"^(?:Error: all (?<failed>\d+) requests failed\.|PARTIAL RESULT: (?<failed>\d+) of \d+ requests failed;[^\n]*?) (?<absent>\d+) of them (?:is a 404|are 404s) that say", RegexOptions.CultureInvariant)]
    private static partial Regex AbsenceBanner();

    [GeneratedRegex(@"^PARTIAL RESULT: (?<failed>\d+) of (?<total>\d+) requests failed;", RegexOptions.CultureInvariant)]
    private static partial Regex PartialBanner();

    internal static bool ShowsAbsence(string tool, string text)
    {
        if (tool != "QueryAzure") return false;
        if (AzureQueryTools.IsAbsent(text)) return true;
        var banner = AbsenceBanner().Match(text);
        return banner.Success && banner.Groups["failed"].Value == banner.Groups["absent"].Value;
    }

    // A successful SDK invocation can still return a refusal, partial data or an asynchronous acknowledgement.
    internal static ToolCoverage Classify(string tool, bool executed, string result, bool retried = false)
    {
        var text = result.TrimStart();
        if (text.StartsWith("HTTP 429 ", StringComparison.Ordinal)) return new("throttled");
        if (text.Contains("\"consent_required\"", StringComparison.Ordinal) && HttpHelper.ConsentActions(text).Length > 0
            && !text.StartsWith("PARTIAL RESULT:", StringComparison.Ordinal)) return new("access_required");
        if (!executed) return new("failed");
        var absent = ShowsAbsence(tool, text);
        var (success, fresh, partial) = Inspect(absent ? text[(text.IndexOf('\n') + 1)..] : text);
        if (absent && !partial && fresh) return new("absent");
        if (!success && !absent) return new("failed", fresh, partial);
        if (text.StartsWith("HTTP 202 ", StringComparison.Ordinal)
            || tool == "ApplyAzureChange" && text.StartsWith("HTTP 201 ", StringComparison.Ordinal)) return new("pending", fresh, true);
        if (partial)
        {
            var banner = PartialBanner().Match(text);
            if (int.TryParse(banner.Groups["total"].Value, out var total) && int.TryParse(banner.Groups["failed"].Value, out var failed))
            {
                int.TryParse(AbsenceBanner().Match(text).Groups["absent"].Value, out var known);
                if (failed > known && failed <= total) return new("partial", fresh, true, failed - known, total);
            }
            return new("partial", fresh, true);
        }
        if (!fresh) return new(text.Contains("cached", StringComparison.Ordinal) ? "cached" : "not_fresh", false);
        return new(retried ? "recovered" : "complete");
    }

    private static bool IncompletePage(JsonElement element)
    {
        if (element.TryGetProperty("properties", out var table) && table.ValueKind == JsonValueKind.Object
            && (table.TryGetProperty("rows", out var records) || table.TryGetProperty("pricesheets", out records))
            && records.ValueKind == JsonValueKind.Array
            && table.TryGetProperty("nextLink", out var next) && next.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(next.GetString())) return true;
        if (element.TryGetProperty("EnumerationResults", out var listing) && listing.ValueKind == JsonValueKind.Object
            && listing.TryGetProperty("NextMarker", out var marker) && marker.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(marker.GetString())) return true;
        if (element.TryGetProperty("$skipToken", out var token) && token.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(token.GetString())) return true;
        if (!element.TryGetProperty("resultTruncated", out var truncated)) return false;
        if (truncated.ValueKind == JsonValueKind.True || truncated.ValueKind == JsonValueKind.String
            && string.Equals(truncated.GetString(), "true", StringComparison.OrdinalIgnoreCase)) return true;
        // Resource Graph can return only one page even with resultTruncated="false".
        return element.TryGetProperty("totalRecords", out var total) && total.ValueKind == JsonValueKind.Number
            && element.TryGetProperty("count", out var count) && count.ValueKind == JsonValueKind.Number
            && total.TryGetInt64(out var totalRows) && count.TryGetInt64(out var rows) && rows < totalRows;
    }

    /// <summary>
    /// Whether a response says that it is itself incomplete: in the host's notice about cut text, at its root or in an object
    /// around its results, or for one of several sources listed there. The items of any other list are data, so a resource with
    /// a "complete" column says nothing about the read.
    /// </summary>
    internal static bool SaysIncomplete(string response)
    {
        var (head, body) = ResponseShaper.SplitPreamble(response);
        if (head.StartsWith("HTTP 202 ", StringComparison.Ordinal) || head.Contains("(PARTIAL RESULT: ", StringComparison.Ordinal)
            || body.Contains("\n[PARTIAL RESULT: ", StringComparison.Ordinal)) return true;
        try
        {
            using var document = JsonDocument.Parse(body);
            return IsRunning(document.RootElement) || IsMarked(document.RootElement);
        }
        catch (JsonException) { return false; }

        static bool IsMarked(JsonElement element) => element.ValueKind == JsonValueKind.Object
            && (IncompletePage(element) || element.EnumerateObject().Any(property => property.Name switch
            {
                "complete" => property.Value.ValueKind == JsonValueKind.False,
                "partial" => property.Value.ValueKind == JsonValueKind.True,
                "status" or "outcome" => property.Value.ValueKind == JsonValueKind.String && IsUnfinished(property.Value.GetString()),
                _ => HoldsCoverage(property.Name) && (IsMarked(property.Value)
                    || property.Name != "rows" && property.Value.ValueKind == JsonValueKind.Array && property.Value.EnumerateArray().Any(IsMarked)),
            }));
    }

    // An operation status URL answers 200 with the state at its root until the operation ends. Only the root is read:
    // the same word in a row is the state of that resource.
    private static bool IsRunning(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
        && status.GetString()!.ToUpperInvariant() is "INPROGRESS" or "RUNNING" or "ACCEPTED";

    private static bool IsUnfinished(string? state) =>
        state is "accepted" or "inProgress" or "dispatching" or "unknown" or "partial" or "ambiguous" or "missing";

    private static bool HoldsCoverage(string name) =>
        name is "_finops" or "sourceEvidence" or "results" or "resolution" or "coverage" or "rows" or "result" or "body";

    internal static (bool Success, bool Fresh, bool Partial) Inspect(string text)
    {
        var success = !string.IsNullOrWhiteSpace(text) && !text.StartsWith("Error", StringComparison.OrdinalIgnoreCase)
            && !text.StartsWith("HTTP 4", StringComparison.Ordinal) && !text.StartsWith("HTTP 5", StringComparison.Ordinal);
        var fresh = !text.Contains("stale_during_cooldown", StringComparison.Ordinal);
        var partial = text.Contains("PARTIAL RESULT", StringComparison.Ordinal) || text.Contains("\"complete\":false", StringComparison.Ordinal)
            || text.Contains("\nResult truncated:", StringComparison.Ordinal) || text.Contains("\nResult truncated to the ", StringComparison.Ordinal)
            || text.Contains("Output omitted to keep the combined result small", StringComparison.Ordinal);

        void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray()) Visit(item);
                return;
            }
            if (element.ValueKind != JsonValueKind.Object) return;
            if (IncompletePage(element)) partial = true;
            foreach (var property in element.EnumerateObject())
            {
                var value = property.Value;
                if (property.Name is "ok" && value.ValueKind == JsonValueKind.False) success = false;
                if (property.Name is "error" && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) success = false;
                if (property.Name is "complete" && value.ValueKind == JsonValueKind.False) partial = true;
                if (property.Name is "partial" && value.ValueKind == JsonValueKind.True) partial = true;
                if (property.Name == "source" && value.ValueKind == JsonValueKind.Object && value.TryGetProperty("Tool", out _))
                {
                    if (value.TryGetProperty("Success", out var sourceSuccess) && sourceSuccess.ValueKind == JsonValueKind.False) success = false;
                    if (value.TryGetProperty("Fresh", out var sourceFresh) && sourceFresh.ValueKind == JsonValueKind.False) fresh = false;
                    if (value.TryGetProperty("Partial", out var sourcePartial) && sourcePartial.ValueKind == JsonValueKind.True) partial = true;
                }
                if (property.Name is "cacheStatus" && value.ValueKind == JsonValueKind.String && value.GetString() is not "queried") fresh = false;
                if (property.Name is "freshness" && value.ValueKind == JsonValueKind.String && value.GetString() is "unknown" or "periodic") fresh = false;
                if (property.Name is "status" or "outcome" && value.ValueKind == JsonValueKind.String)
                {
                    if (value.GetString() is "failed" or "cancelled") success = false;
                    if (IsUnfinished(value.GetString())) partial = true;
                }
                if (HoldsCoverage(property.Name)) Visit(value);
            }
        }

        // 202 Accepted means the source has not finished; the result is not complete evidence.
        if (text.StartsWith("HTTP 202 ", StringComparison.Ordinal)) partial = true;
        var body = Infrastructure.ResponseShaper.SplitPreamble(text).Body;
        try
        {
            using var document = JsonDocument.Parse(body);
            // An MCP tool result (Microsoft Learn) reports its own failure as a root isError; a row or column of that
            // name in API data is not a failure.
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("isError", out var isError)
                && isError.ValueKind == JsonValueKind.True) success = false;
            if (IsRunning(document.RootElement)) partial = true;
            Visit(document.RootElement);
        }
        catch (JsonException)
        {
            // Line-oriented results (fan-out, cropped query results, schemas) carry their provenance on RESOLUTION or Coverage lines.
            foreach (var line in body.Split('\n').Where(line => line.StartsWith("RESOLUTION", StringComparison.Ordinal) || line.StartsWith("Coverage: ", StringComparison.Ordinal)))
            {
                var start = line.IndexOf('{');
                if (start < 0) continue;
                try { using var document = JsonDocument.Parse(line[start..]); Visit(document.RootElement); }
                catch (JsonException) { partial = true; }
            }
        }
        return (success, fresh, partial);
    }
}
