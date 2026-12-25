using System.Text.Json;
using System.Text.Json.Serialization;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;

namespace LiveEvaluations;

// Compare the requested reads privately. Only closed labels leave the evaluator, never paths, arguments or request hashes.
public sealed record QueryTrace(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("repeat")] string? Repeat,
    [property: JsonPropertyName("phase")] string? Phase)
{
    public static QueryTrace?[] Describe(IReadOnlyList<ToolResult> tools)
    {
        var traces = new QueryTrace?[tools.Count];
        var seen = new Dictionary<string, HashSet<(string Query, string Combine)>>(StringComparer.Ordinal);
        foreach (var i in Enumerable.Range(0, tools.Count).OrderBy(index => tools[index].StartedMs))
        {
            var tool = tools[i];
            if (tool.Name != "QueryAzure") continue;
            using var document = ModelJson.TryParse(tool.Arguments, JsonValueKind.Object);
            if (document is null) continue;
            var args = document.RootElement;
            string Field(string name) => args.TryGetProperty(name, out var value) ? ModelJson.Text(value).Trim() : "";
            var urls = AzureQueryTools.Urls(Field("url"));
            var query = Field("query");
            var combine = Field("combine");
            if (urls.Length == 0)
            {
                if (query.Length > 0 && combine.Length == 0) traces[i] = new("calculation", null, null);
                else if (combine.Length > 0 && Field("batchRef").Length > 0)
                    traces[i] = new("cost", "reprojected", tool.Result.StartsWith("Error: the combine query failed:", StringComparison.Ordinal)
                        ? "projection_failed" : tool.Result.Contains("\"cacheStatus\":\"cached\"", StringComparison.Ordinal) ? "cached" : null);
                continue;
            }
            if (urls.Length > AzureQueryTools.MaxUrls) continue;
            var targets = urls.Select(AzureQueryTools.ResolveTarget).OfType<Uri>().ToArray();
            if (targets.Length != urls.Length) continue;
            var sources = targets.Select(SourceOf).Distinct().ToArray();
            var method = Field("method").ToUpperInvariant();
            var key = CostQueryCoordinator.RequestKey("", method.Length == 0 ? "GET" : method,
                string.Join('\n', targets.Select(uri => uri.AbsoluteUri)), Field("body"));
            if (!seen.TryGetValue(key, out var projections)) seen[key] = projections = [];
            var first = projections.Count == 0;
            var changed = projections.Add((query, combine));
            var text = tool.Result;
            var phase = text.StartsWith("Error: the query failed:", StringComparison.Ordinal)
                || text.StartsWith("Error: the combine query failed:", StringComparison.Ordinal) ? "projection_failed"
                : text.StartsWith("HTTP 400 ", StringComparison.Ordinal) && text.EndsWith("No request was sent.", StringComparison.Ordinal) ? "preflight"
                : text.Contains("too large to return. Repeat the request with query", StringComparison.Ordinal) ? "schema"
                : text.Contains("\"cacheStatus\":\"cached\"", StringComparison.Ordinal) ? "cached" : null;
            traces[i] = new(sources.Length == 1 ? sources[0] : "mixed", first ? null : changed ? "reprojected" : "repeated", phase);
        }
        return traces;
    }

    private static string SourceOf(Uri uri)
    {
        var service = AzureQueryTools.Classify(uri);
        if (service != AzureQueryTools.Service.Arm) return service.ToString();
        var type = AzureQueryTools.ResourceTypeOf(uri.AbsolutePath);
        return type?.Namespace.ToLowerInvariant() switch
        {
            "microsoft.costmanagement" => "cost",
            "microsoft.resourcegraph" => "inventory",
            _ => "Arm"
        };
    }
}

/// <summary>One tool call placed on the run clock. Offsets are null when the stream carried no timing for the call.</summary>
public sealed record TimelineCall(int Order, int Round, ToolResult Tool, bool Succeeded, double? StartSeconds, double? EndSeconds, double? DurationSeconds);

/// <summary>
/// End-to-end shape of one evaluated turn: how long it took, how the tool calls were sequenced and overlapped,
/// and how much of the wall clock was tool execution versus model reasoning and answer generation.
/// </summary>
public sealed record SessionTimeline(double TotalSeconds, double? FirstTokenSeconds, int ToolCalls, int FailedToolCalls, int Rounds,
    int MaxConcurrentTools, double ToolWallSeconds, double ModelSeconds, TimelineCall[] Calls)
{
    public static SessionTimeline From(RunCapture run, bool signedOut = false)
    {
        static double Seconds(long milliseconds) => Math.Round(milliseconds / 1000d, 2);
        static bool Timed(ToolResult tool) => tool.StartedMs >= 0 && tool.CompletedMs >= tool.StartedMs;

        var ordered = run.Tools.Select((tool, index) => (Tool: tool, Index: index))
            .OrderBy(item => Timed(item.Tool) ? 0 : 1).ThenBy(item => item.Tool.StartedMs).ThenBy(item => item.Index)
            .ToArray();
        var calls = new List<TimelineCall>(ordered.Length);
        var round = 0;
        var roundEnd = long.MinValue;
        long wall = 0, spanStart = -1, spanEnd = -1;
        foreach (var (tool, _) in ordered)
        {
            if (!Timed(tool))
            {
                calls.Add(new(calls.Count + 1, 0, tool, EvaluationGate.Succeeded(tool, signedOut), null, null, null));
                continue;
            }
            // A round is a group of calls that overlap in time; a call starting after every earlier call finished begins a new round.
            if (tool.StartedMs >= roundEnd) round++;
            roundEnd = Math.Max(roundEnd, tool.CompletedMs);
            if (spanStart < 0 || tool.StartedMs > spanEnd)
            {
                if (spanStart >= 0) wall += spanEnd - spanStart;
                (spanStart, spanEnd) = (tool.StartedMs, tool.CompletedMs);
            }
            else spanEnd = Math.Max(spanEnd, tool.CompletedMs);
            calls.Add(new(calls.Count + 1, round, tool, EvaluationGate.Succeeded(tool, signedOut),
                Seconds(tool.StartedMs), Seconds(tool.CompletedMs), Seconds(tool.CompletedMs - tool.StartedMs)));
        }
        if (spanStart >= 0) wall += spanEnd - spanStart;

        var concurrent = 0;
        var maxConcurrent = 0;
        foreach (var (_, delta) in ordered.Where(item => Timed(item.Tool))
            .SelectMany(item => new[] { (At: item.Tool.StartedMs, Delta: 1), (At: item.Tool.CompletedMs, Delta: -1) })
            .OrderBy(change => change.At).ThenBy(change => change.Delta))
            maxConcurrent = Math.Max(maxConcurrent, concurrent += delta);

        var total = Math.Max(0, run.DurationMs);
        return new(Seconds(total), run.FirstTokenMs is { } first ? Seconds(first) : null, run.Tools.Length,
            calls.Count(call => !call.Succeeded), round, maxConcurrent, Seconds(wall), Seconds(Math.Max(0, total - wall)), calls.ToArray());
    }
}
