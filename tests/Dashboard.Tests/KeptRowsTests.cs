using System.Text.Json;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;
using Microsoft.Extensions.AI;

namespace Dashboard.Tests;

// The model retyped a query's rows into the report payload, which was slow and could drop or alter rows. The host now
// keeps the rows a query returned and a report sheet names them.
[Collection("Tool execution")]
public sealed class KeptRowsTests
{
    private const string Vms = "HTTP 200 OK\n{\"data\":[{\"name\":\"vm-a\",\"cost\":10.5,\"tags\":{\"env\":\"prod\"}},{\"name\":\"=vm-b\",\"cost\":null,\"tags\":null}]}";

    [Fact]
    public async Task ReportSheetsTakeTheirRowsFromTheQuery()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep(Vms, "data.Select(r => new { r.name, r.cost, r.tags })", "vms", out var shown);
        Assert.Contains("Kept whole for GenerateDataReport in this turn: 2 rows as vms (name, cost, tags).", shown);

        var csv = await Report("csv", "{\"title\":\"Synthetic\",\"source\":\"Synthetic\",\"sheets\":[{\"name\":\"VMs\",\"rowsFrom\":\"vms\",\"columns\":{\"cost\":\"Cost (USD)\",\"name\":\"VM\"},\"sourceRowCount\":7}]}");
        Assert.Equal(["Cost (USD),VM", "10.5,vm-a", ",'=vm-b"], csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Contains("\"{\"\"env\"\":\"\"prod\"\"}\"", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"vms\"}]}"));
        Assert.StartsWith("name,tags", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"vms\",\"columns\":[\"name\",\"tags\"]}]}"));
    }

    [Theory]
    [InlineData("{\"rowsFrom\":\"other\"}", "no rows are kept under that name in this turn (kept: vms)")]
    [InlineData("{\"rowsFrom\":\"vms\",\"columns\":[\"VM\",\"Cost\"]}", "The result's properties are: name, cost, tags.")]
    [InlineData("{\"rowsFrom\":\"vms\",\"rows\":[[1]]}", "give rowsFrom or rows, not both")]
    [InlineData("{\"rowsFrom\":3}", "rowsFrom must be the name given to keepAs")]
    public async Task UnusableReferencesSayWhatToCorrect(string sheet, string error)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep(Vms, "data", "vms", out _);
        Assert.Contains(error, await Report("csv", $"{{\"sheets\":[{sheet}]}}"));
    }

    [Fact]
    public async Task RowsAreKeptWholeWhenTheModelSeesOnlyPartOfThem()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var rows = string.Join(',', Enumerable.Range(0, 2_000).Select(index => $"{{\"name\":\"synthetic-resource-{index:0000}\",\"cost\":{index}}}"));
        Keep($"HTTP 200 OK\n{{\"data\":[{rows}]}}", "data.Where(r => r.cost >= 0).Select(r => new { r.name, r.cost })", "all", out var shown);

        Assert.True(shown.Length < 60_000);
        Assert.Contains("Shown in part: ", shown);
        Assert.Contains("2000 rows as all", shown);
        Assert.False(EvidenceInspector.Inspect(shown).Partial);
        var csv = await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"all\"}]}");
        Assert.Equal(2_001, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("synthetic-resource-1999,1999", csv);
    }

    [Fact]
    public async Task IncompleteSourcesStayMarkedInTheReport()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var rows = RowKeeper.For("costs", 2)!;
        var text = await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, "value.Select(v => new { v.name })",
            (url, _) => Task.FromResult(url == "/a" ? "HTTP 200 OK\n{\"value\":[{\"name\":\"a\"}]}" : "HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}"), default, null, rows);
        var shown = rows.Store(text);

        Assert.Contains("1 rows as costs (name)", shown);
        Assert.Contains("rows may be missing", shown);
        Assert.True(EvidenceInspector.Inspect(shown).Partial);
        Assert.Contains("Synthetic (incomplete source read: rows may be missing)", await Report("html", "{\"source\":\"Synthetic\",\"sheets\":[{\"rowsFrom\":\"costs\"}]}"));
    }

    [Fact]
    public async Task SeveralResponsesAndSeveralListsEachKeepTheirRows()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Task<string> Send(string url, CancellationToken _) => Task.FromResult($"HTTP 200 OK\n{{\"value\":[{{\"name\":\"{url[1..]}\",\"cost\":2}}]}}");

        var joined = RowKeeper.For("perUrl", 2)!;
        Assert.Contains("2 rows as perUrl (name, cost)", joined.Store(await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, "value", Send, default, null, joined)));
        Assert.Equal(["a", "b"], turn.KeptRows["perUrl"].Rows.Select(row => row[0]!.GetValue<string>()));

        var combined = RowKeeper.For("views", 1)!;
        var shown = combined.Store(await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, null, Send, default,
            "new { items = responses.SelectMany(r => r.value).Select(v => new { v.name }), total = responses.Sum(r => r.value.Sum(v => v.cost ?? 0)) }", combined));
        Assert.Contains("2 rows as views.items (name)", shown);
        Assert.Contains("\"total\":4", shown);
    }

    [Theory]
    [InlineData("data", "../vms", "keepAs must be 1 to 40 letters")]
    [InlineData("Enumerable.Range(0, 5001).Select(i => new { i })", "many", "the result has 5,001 rows and a report holds 5,000")]
    public void RowsThatCannotBecomeAReportAreNotKept(string query, string name, string reason)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var many = $"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Repeat("{\"i\":1}", 5_001))}]}}";
        Keep(name == "many" ? many : Vms, name == "many" ? "data" : query, name, out var shown);
        Assert.Contains("Rows not kept for a report: " + reason, shown);
        Assert.Empty(turn.KeptRows);
    }

    [Fact]
    public void AFailedReadKeepsNothingAndRowsEndWithTheTurn()
    {
        using (var turn = new ToolExecutionContext("kept", 101, default))
        {
            const string denied = "HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}";
            Keep(denied, "data", "vms", out var shown);
            Assert.Equal(denied, shown);
            Keep(Vms, "data", "vms", out _);
            Assert.Single(turn.KeptRows);
        }
        using var next = new ToolExecutionContext("kept", 101, default);
        Assert.Empty(next.KeptRows);
    }

    private static void Keep(string response, string query, string name, out string shown)
    {
        var rows = RowKeeper.For(name, 1)!;
        shown = rows.Store(AzureQueryTools.Crop(response, query, null, default, rows));
    }

    private static async Task<string> Report(string format, string dataJson)
    {
        var result = await new ReportTools(101).Create().Single().InvokeAsync(new AIFunctionArguments { ["format"] = format, ["dataJson"] = dataJson });
        var text = Assert.IsType<JsonElement>(result).GetString()!;
        if (!text.StartsWith("__HTML_READY__:", StringComparison.Ordinal)) return text;
        var identifier = text.Split(':')[1];
        try { return await File.ReadAllTextAsync(ArtifactStore.Default.Find(identifier, 101)!.Path); }
        finally { ArtifactStore.Default.Remove(identifier, 101); }
    }
}
