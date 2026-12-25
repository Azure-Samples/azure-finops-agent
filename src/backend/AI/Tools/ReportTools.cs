using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.Infrastructure;
using Microsoft.Extensions.AI;

namespace AzureFinOps.Dashboard.AI.Tools;

public sealed class ReportTools(long owner)
{
    // Runs from a file like the upload helper: Windows caps a command line at 32,767 characters, and with charts the
    // exporter is about 24,000 once escaped.
    private static readonly Lazy<string> HelperScript = new(() => UploadedFileTools.WriteHelperScript("report_export.py"), LazyThreadSafetyMode.PublicationOnly);

    private sealed record ReportRows(string Json, bool Partial);

    private static string Schema(IEnumerable<string> columns) =>
        JsonSerializer.Serialize(columns.Order(StringComparer.OrdinalIgnoreCase)).ToUpperInvariant();

    internal static string RowsReference(string json, string provenance)
    {
        if (ToolExecutionContext.Current is not { Interactive: true } context || !json.StartsWith('[')) return "";
        using var document = JsonDocument.Parse(json);
        var rows = document.RootElement;
        if (rows.GetArrayLength() is 0 or > 5000 || rows[0].ValueKind != JsonValueKind.Object) return "";
        var columns = rows[0].EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (columns.Count is 0 or > 50 || columns.Contains("")) return "";
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || row.GetPropertyCount() != columns.Count) return "";
            foreach (var field in row.EnumerateObject())
                if (!columns.Contains(field.Name) || field.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object) return "";
        }
        var key = "r_" + Guid.NewGuid().ToString("N")[..16];
        var source = new ReportRows(json, EvidenceInspector.Inspect(provenance).Partial);
        if (!context.Remember(key, source, json.Length, forReport: true)) return "";
        context.ReportSchemas.TryAdd(Schema(columns), 0);
        return $"rowsRef: {key} ({rows.GetArrayLength()} rows)\n";
    }

    // Resolve whole rows, not cell references. A name and identifier must come from the same record.
    private string? BindRows(JsonArray sheets, out bool partial)
    {
        partial = false;
        var context = ToolExecutionContext.Current;
        foreach (var sheet in sheets.OfType<JsonObject>())
        {
            if (!sheet.TryGetPropertyValue("rowsRef", out var reference))
            {
                if (context?.UserId == owner && sheet.ContainsKey("sourceRowCount") && sheet["columns"] is JsonArray names
                    && context.ReportSchemas.ContainsKey(Schema(names.Select(n => n?.ToString() ?? ""))))
                    return "Error: use the rowsRef returned for these source columns instead of copying values. Omit rows and sourceRowCount.";
                continue;
            }
            if (context?.UserId != owner || reference is not JsonValue value || !value.TryGetValue<string>(out var key)
                || !key.StartsWith("r_", StringComparison.Ordinal) || context.Find<ReportRows>(key) is not { } source)
                return "Error: report rows unavailable or expired. Project the source again in this turn.";
            if (sheet.ContainsKey("rows") || sheet.ContainsKey("sourceRowCount"))
                return "Error: rowsRef supplies all rows and their count. Omit rows and sourceRowCount.";
            var input = JsonNode.Parse(source.Json)!.AsArray();
            if (!sheet.ContainsKey("columns"))
                sheet["columns"] = JsonSerializer.SerializeToNode(input[0]!.AsObject().Select(p => p.Key));
            if (sheet["columns"] is not JsonArray columns || columns.Count is 0 or > 50)
                return "Error: a rowsRef sheet needs 1 to 50 source columns.";
            var fields = new List<string>();
            foreach (var column in columns)
            {
                if (column is not JsonValue name || !name.TryGetValue<string>(out var field)
                    || !input[0]!.AsObject().ContainsKey(field) || fields.Contains(field))
                    return "Error: rowsRef columns must be distinct, exact source field names. Omit columns to use all fields.";
                fields.Add(field);
            }
            var output = new JsonArray();
            foreach (var row in input)
                output.Add(new JsonArray(fields.Select(field => row![field]?.DeepClone()).ToArray()));
            sheet.Remove("rowsRef");
            sheet["rows"] = output;
            sheet["sourceRowCount"] = input.Count;
            partial |= source.Partial;
        }
        return null;
    }

    public IEnumerable<AIFunction> Create()
    {
        yield return AIFunctionFactory.Create(GenerateDataReport, "GenerateDataReport",
            "Generate a downloadable CSV, XLSX workbook or filterable HTML report from verified data. Filter and aggregate at the source. For each flat QueryAzure result with a rowsRef, supply a sheet {name,rowsRef} instead of copying cells or counts. The formatter does not query or recover omitted data. Maximum 5000 total rows, 50 columns and 10 sheets. Include every requested output row in this turn: an inventory, complete list, or question asking which users/resources/VMs/recommendations match is full-report intent and must not end as a top-N preview when the complete set fits the limits. For source rows without a reference, give the query's row count as sourceRowCount: a payload whose rows do not match it is rejected whole and must be written again, so never adjust it to hide missing rows. For text you wrote yourself (a proposal, narrative or notes) there is no source count: leave sourceRowCount out. A top-N preview is not a full report. If the requested output exceeds limits, disclose the exact gap and agree a narrower or aggregated output instead of silently dropping rows or changing sourceRowCount. A document with sections, explanations and graphs is one HTML or XLSX report: each sheet is a section that can carry text (its short explanation or advice) and a chart drawn from that sheet's own rows ({type: bar, horizontal_bar, line or pie; label: the category column; values: 1 to 4 numeric columns, 1 for pie; at most 100 rows, 12 for pie}), so no figure is typed twice and the document needs no RenderChart. HTML shows the text and chart above the section's table; XLSX adds an Excel chart beside the table and a Notes sheet with the texts; CSV holds one table only.");
    }

    private async Task<string> GenerateDataReport(
        [Description("csv, xlsx, or html")] string format,
        [Description("JSON object: {title, source, sheets:[{name, text (optional), columns:[string], rows:[[scalar]], sourceRowCount:number (optional), chart (optional): {type, label, values:[string], title}}]}. For query results prefer {name, rowsRef} using the returned reference instead of rows and sourceRowCount. Optional columns select exact source fields. Never retype identifiers. For literal rows, sourceRowCount is the row count the source query returned, not a value adjusted to hide missing rows, and is left out for authored text. A chart's label and values name columns of its own sheet. Retain evidence and timestamp, or state timestamp unknown.")] string dataJson,
        [Description("Display filename without extension.")] string? filename = null,
        [Description("Only for a correction: the file ID from this turn's earlier GenerateDataReport marker of the same format. Omit for independent files.")] string? replacesFileId = null,
        CancellationToken cancellationToken = default)
    {
        format = format.ToLowerInvariant();
        if (format is not ("csv" or "xlsx" or "html")) return "Error: supported formats are csv, xlsx, html.";
        var context = ToolExecutionContext.Current;
        if (replacesFileId is not null && (context?.UserId != owner || !context.IssuedReports.ContainsKey(replacesFileId)))
            return "Error: only a report generated in this turn can be replaced.";
        if (dataJson.Length > 2 * 1024 * 1024) return "Error: report data exceeds the 2 MB limit.";
        JsonNode? data;
        try { data = JsonNode.Parse(dataJson, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        catch (JsonException) { return "Error: report data must be valid JSON."; }
        if (data is not JsonObject report || report["sheets"] is not JsonArray sheets || sheets.Count is < 1 or > 10)
            return "Error: report data needs 1 to 10 sheets.";
        if (BindRows(sheets, out var partial) is { } error) return error;
        if (partial)
        {
            report["source"] = "Partial coverage. Unavailable scopes are unknown. " + report["source"];
            filename = "Partial-" + (filename ?? "FinOps-Report");
        }
        var input = JsonSerializer.Serialize(new { format, data });
        if (input.Length > 2 * 1024 * 1024) return "Error: resolved report data exceeds the 2 MB limit.";
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("FINOPS_PYTHON") ?? (OperatingSystem.IsWindows() ? "python" : "python3"),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        start.ArgumentList.Add(HelperScript.Value);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { }
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            cancellationToken.ThrowIfCancellationRequested();
            return "Error: report generation timed out.";
        }
        await stderr;
        if (process.ExitCode != 0) return "Error: report generation failed.";
        using var response = JsonDocument.Parse(await stdout);
        if (!response.RootElement.GetProperty("ok").GetBoolean()) return "Error: " + response.RootElement.GetProperty("error").GetString();
        var content = Convert.FromBase64String(response.RootElement.GetProperty("contentBase64").GetString()!);
        var mime = format switch { "csv" => "text/csv", "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "text/html" };
        var name = TempFileHelper.SanitizeFilename(filename ?? "FinOps-Report", "FinOps-Report") + "." + format;
        if (replacesFileId is not null && (ArtifactStore.Default.Find(replacesFileId, owner)?.ContentType != mime
            || !context!.IssuedReports.TryRemove(replacesFileId, out _)))
            return "Error: the original report must still be available, unreplaced and in the same format.";
        var entry = ArtifactStore.Default.Register(owner, name, mime, content, replacesFileId);
        if (context?.UserId == owner) context.IssuedReports.TryAdd(entry.Id, 0);
        var rows = response.RootElement.GetProperty("rows").GetInt32();
        return $"__HTML_READY__:{entry.Id}:{entry.FileName}:{rows} rows ({format.ToUpperInvariant()}){(partial ? " · Partial coverage" : "")}";
    }
}