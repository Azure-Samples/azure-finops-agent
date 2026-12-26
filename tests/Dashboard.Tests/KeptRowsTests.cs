using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AzureFinOps.Dashboard.AI;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Auth;
using AzureFinOps.Dashboard.Infrastructure;
using AzureFinOps.Dashboard.Jobs;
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
        var shown = rows.Finish(text);

        Assert.Contains("1 rows as costs (name)", shown);
        Assert.Contains("rows may be missing", shown);
        Assert.True(EvidenceInspector.Inspect(shown).Partial);
        Assert.Contains("<strong>Incomplete source read: rows may be missing</strong>", await Report("html", Sheet));
        Assert.StartsWith("name,Incomplete source read: rows may be missing", await Report("csv", Sheet));
        Assert.Contains(await WorkbookNotes(Sheet), cell => cell == "Incomplete source read: rows may be missing");
        var label = await new ReportTools(101).Create().Single().InvokeAsync(new AIFunctionArguments { ["format"] = "csv", ["dataJson"] = Sheet });
        Assert.EndsWith(":1 rows (CSV, incomplete source read)", Assert.IsType<JsonElement>(label).GetString());
    }

    private const string Sheet = "{\"source\":\"Synthetic\",\"sheets\":[{\"rowsFrom\":\"costs\"}]}";

    // A source can say that it is incomplete below its root. A query's result does not show that, so the coverage line does.
    [Theory]
    [InlineData("\"results\":{\"partial\":true}")]
    [InlineData("\"status\":\"inProgress\"")]
    [InlineData("\"status\":\"InProgress\"")]
    [InlineData("\"status\":\"Running\"")]
    [InlineData("\"EnumerationResults\":{\"NextMarker\":\"synthetic-marker\"}")]
    [InlineData("\"sourceEvidence\":{\"outcome\":\"unknown\"}")]
    [InlineData("\"results\":[{\"outcome\":\"succeeded\"},{\"outcome\":\"succeeded\",\"partial\":true}]")]
    public async Task ASourceThatSaysItIsIncompleteStaysPartialWhenItIsCropped(string mark)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var items = string.Join(',', Enumerable.Range(0, 2_000).Select(index => $"{{\"name\":\"synthetic-resource-{index:0000}\"}}"));
        var response = $"HTTP 200 OK\n{{{mark},\"items\":[{items}]}}";
        Assert.True(EvidenceInspector.Inspect(response).Partial);

        Keep(response, "items.Select(r => new { r.name })", "costs", out var kept);
        Assert.Contains("Shown in part: ", kept);
        Assert.Contains("rows may be missing", kept);
        var combined = await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, null, (_, _) => Task.FromResult(response), default, "responses.Sum(r => r.items.Count())");
        Assert.EndsWith("Combined result:\n4000", combined);
        foreach (var shown in new[] { kept, combined, AzureQueryTools.Crop(response, "items.Count()", null, default), AzureQueryTools.Crop(response, null, null, default) })
            Assert.Equal("partial", EvidenceInspector.Classify("QueryAzure", true, shown).State);
    }

    // A resource's own "complete" column marked the whole read, and every report made from it, as incomplete.
    [Theory]
    [InlineData("{\"totalRecords\":2,\"count\":2,\"data\":[{\"name\":\"vm-a\",\"complete\":false},{\"name\":\"vm-b\",\"complete\":true}],\"facets\":[],\"resultTruncated\":\"false\"}", "data")]
    [InlineData("{\"rows\":[{\"name\":\"vm-a\",\"partial\":true},{\"name\":\"vm-b\",\"status\":\"unknown\"}]}", "rows")]
    [InlineData("[{\"name\":\"vm-a\",\"status\":\"partial\"},{\"name\":\"vm-b\"}]", "it")]
    [InlineData("{\"status\":\"Succeeded\",\"EnumerationResults\":{\"NextMarker\":\"\"},\"rows\":[{\"name\":\"vm-a\",\"status\":\"Running\"},{\"name\":\"vm-b\",\"status\":\"InProgress\"}]}", "rows")]
    [InlineData("{\"value\":[{\"name\":\"vm-a\",\"properties\":{\"complete\":false}},{\"name\":\"vm-b\"}]}", "value")]
    public async Task AColumnNamedLikeACoverageMarkDoesNotMarkTheRead(string body, string list)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var response = $"HTTP 200 OK\n{body}";
        Keep(response, $"{list}.Select(r => new {{ r.name }})", "costs", out var kept);
        Assert.DoesNotContain("rows may be missing", kept);
        Assert.StartsWith("name\r\n", await Report("csv", Sheet));
        var combined = await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, null, (_, _) => Task.FromResult(response), default, $"responses.Sum(r => r{(list == "it" ? "" : "." + list)}.Count())");
        Assert.EndsWith("Combined result:\n4", combined);
        foreach (var shown in new[] { kept, combined, AzureQueryTools.Crop(response, $"{list}.Count()", null, default) })
            Assert.Equal("complete", EvidenceInspector.Classify("QueryAzure", true, shown).State);
    }

    // The host says under a cut body that it is cut, and a query's result no longer shows that notice.
    [Fact]
    public void ACutBodyStaysPartialWhenItIsCropped()
    {
        var response = "HTTP 200 OK\nfirst line\nsecond li\n\n[PARTIAL RESULT: showing first 1KB of 2KB. Narrow or aggregate the query before making a complete-coverage claim.]";
        Assert.Equal("partial", EvidenceInspector.Classify("QueryAzure", true, AzureQueryTools.Crop(response, "lines.Take(1)", null, default)).State);
    }

    // Rows cut only from the model's view were reported as a partial read, although the file holds every one of them.
    [Fact]
    public async Task RowsCutOnlyFromTheModelsViewAreNotAPartialRead()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        static string Response(string url) => $"HTTP 200 OK\n{{\"value\":[{string.Join(',', Enumerable.Range(0, 1_200).Select(index => $"{{\"name\":\"synthetic-{url[1..]}-{index:0000}-{new string('x', 30)}\"}}"))}]}}";
        string[] urls = ["/a", "/b", "/c", "/d"];
        Task<string> Read(RowKeeper? rows) => AzureQueryTools.FanOutAsync(urls, "GET", null, "value.Select(v => new { v.name })", (url, _) => Task.FromResult(Response(url)), default, null, rows);

        var rows = RowKeeper.For("all", urls.Length)!;
        var kept = rows.Finish(await Read(rows));
        Assert.Contains("4800 rows as all (name)", kept);
        Assert.Contains("its rows are kept for the report", kept);
        Assert.DoesNotContain("PARTIAL RESULT", kept);
        Assert.False(EvidenceInspector.Inspect(kept).Partial);

        // The same cut without kept rows is a partial read, also when keeping them was refused.
        Assert.Contains("PARTIAL RESULT", await Read(null));
        urls = ["/a", "/b", "/c", "/d", "/e"];
        rows = RowKeeper.For("more", urls.Length)!;
        var refused = rows.Finish(await Read(rows));
        Assert.Contains("Rows not kept for a report: the result has 6,000 rows", refused);
        Assert.Contains("PARTIAL RESULT", refused);
    }

    [Fact]
    public void ParallelCallsNeverOverwriteEachOthersRowsAndALaterCallReplacesThem()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var large = $"HTTP 200 OK\n{{\"data\":[{{\"name\":\"{new string('x', 1_500_000)}\"}}]}}";
        RowKeeper first = RowKeeper.For("vms", 1)!, second = RowKeeper.For("vms", 1)!;
        Assert.Contains("1 rows as vms", first.Finish(AzureQueryTools.Crop(large, "data", null, default, first)));
        Assert.Contains("Rows not kept for a report: another call of the same response already kept its rows as vms", second.Finish(AzureQueryTools.Crop(Vms, "data", null, default, second)));

        // Each replacement gives back what it replaces, so the turn's budget is what is held, not what was ever read.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Keep(large, "data", "vms", out var shown);
            Assert.Contains("1 rows as vms", shown);
        }
        Keep(large, "data", "other", out _);
        Keep(large, "data", "third", out var full);
        Assert.Contains("Rows not kept for a report: the result is too large", full);
        Assert.Equal(["other", "vms"], turn.KeptRows.Keys.Order());
    }

    // A refused or failed read left the rows an earlier call had kept under its name, so a report could show the wrong ones.
    [Theory]
    [InlineData("HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}", "data")]
    [InlineData("HTTP 200 OK\n{\"data\":[{\"name\":\"vm-c\"}]}", "data.Selec(r => r.name)")]
    [InlineData(null, "data")]
    public async Task ACallThatKeepsNothingLeavesNoOlderRowsUnderItsName(string? response, string query)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep(Vms, "data", "vms", out _);
        Keep(Vms, "data", "others", out _);
        // Without a response of its own, a case reads more rows than a report holds.
        Keep(response ?? $"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Repeat("{\"name\":\"vm-c\"}", 5_001))}]}}", query, "vms", out var shown);

        Assert.DoesNotContain("Kept whole", shown);
        Assert.Contains("no rows are kept under that name in this turn (kept: others)", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"vms\"}]}"));
    }

    // A cached read finishes before the next parallel call starts, so only the model's response tells the two apart.
    [Fact]
    public async Task ParallelCallsThatFinishAtOnceKeepTheirOwnRows()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var read = AIFunctionFactory.Create((string name) =>
        {
            Keep($"HTTP 200 OK\n{{\"data\":[{{\"name\":\"{name}\"}}]}}", "data", "vms", out var shown);
            return shown;
        }, "Read");
        using var client = new FunctionInvokingChatClient(new ScriptedClient(["a", "b"], ["c"])) { AllowConcurrentInvocation = true };
        var response = await client.GetResponseAsync("synthetic", new ChatOptions { Tools = [read] });

        var results = response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Select(result => result.Result!.ToString()!).ToArray();
        Assert.Equal([true, false, true], results.Select(result => result.Contains("1 rows as vms")));
        Assert.Equal("c", turn.KeptRows["vms"].Rows.Single()!["name"]!.GetValue<string>());
    }

    private sealed class ScriptedClient(params string[][] rounds) : IChatClient
    {
        private int _round;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var calls = _round < rounds.Length ? rounds[_round++] : null;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, calls is null ? [new TextContent("done")]
                : [.. calls.Select(name => new FunctionCallContent($"call-{name}", "Read", new Dictionary<string, object?> { ["name"] = name }))])));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    // The limits are checked before a row is copied, so one small payload cannot expand into a huge report.
    [Fact]
    public async Task ReportsAreCheckedBeforeTheirRowsAreExpanded()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep($"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Range(0, 3_000).Select(index => $"{{\"i\":{index}}}"))}]}}", "data", "many", out _);
        Keep($"HTTP 200 OK\n{{\"data\":[{{\"name\":\"{new string('x', 1_000_000)}\"}}]}}", "data", "wide", out _);
        const string many = "{\"rowsFrom\":\"many\"}";

        Assert.Contains("Sheet 2 brings the report to 6,000 rows and it holds 5,000", await Report("xlsx", $"{{\"sheets\":[{many},{many}]}}"));
        Assert.Contains("at most 10 sheets", await Report("xlsx", $"{{\"sheets\":[{string.Join(',', Enumerable.Repeat(many, 11))}]}}"));
        Assert.Contains("at most 50 columns", await Report("csv", $"{{\"sheets\":[{{\"rowsFrom\":\"many\",\"columns\":[{string.Join(',', Enumerable.Repeat("\"i\"", 51))}]}}]}}"));
        Assert.Contains("over 2 MB", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"wide\",\"columns\":[\"name\",\"name\",\"name\"]}]}"));

        // Rows the model wrote itself count towards the same limit, and so do the escapes of a nested value.
        Assert.Contains("over 2 MB", await Report("xlsx", $"{{\"sheets\":[{{\"rowsFrom\":\"wide\"}},{{\"columns\":[\"text\"],\"rows\":[[\"{new string('y', 1_200_000)}\"]]}}]}}"));
        Keep($"HTTP 200 OK\n{{\"data\":[{{\"tags\":{{\"a\":\"{new string('/', 10)}{string.Concat(Enumerable.Repeat("\\\\", 400_000))}\"}}}}]}}", "data", "nested", out _);
        Assert.Contains("over 2 MB", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"nested\",\"columns\":[\"tags\",\"tags\"]}]}"));
    }

    // The checked size left out what separates rows and columns, and the payload spelled every accented letter as six characters.
    [Theory]
    [InlineData("{\"name\":\"Zo\u00EB & S\u00F8n's \uD83D\uDE00\",\"tags\":{\"\u00E9\":\"\\\"\\\\\"}}", "{\"name\":\"N\u00E5vn\",\"tags\":\"M\u00E6rker\"}")]
    [InlineData("{\"a\":1}", "[\"a\"]")]
    // The columns the sheet gives are replaced by the headers made from them, and both were counted.
    [InlineData("{\"a\":1}", "{\"a\":\"A long header, given once and written once: ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------\"}")]
    public void TheCheckedSizeCoversThePayload(string row, string columns)
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep($"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Repeat(row, 500))}]}}", "data", "all", out _);
        var authored = new string('\u00E9', 1_000);
        long Payload(int letters, out string? problem)
        {
            var report = JsonNode.Parse($"{{\"title\":\"{authored}{new string('x', letters)}\",\"sheets\":[{{\"rowsFrom\":\"all\",\"columns\":{columns}}}]}}")!.AsObject();
            (problem, _) = KeptRows.Expand(report);
            return report.ToJsonString(KeptRows.Plain).Length;
        }

        var size = Payload(0, out var problem);
        Assert.Null(problem);
        // One character over the limit is refused, and the count is close enough not to refuse a report that fits.
        Payload(RowKeeper.MaxCharacters - (int)size + 1, out problem);
        Assert.Contains("over 2 MB", problem);
        Payload(RowKeeper.MaxCharacters - (int)size - 200, out problem);
        Assert.Null(problem);
    }

    // The report tool hands its data to the exporter as UTF-8, whatever the platform's own encoding is.
    [Fact]
    public async Task AccentedRowsReachTheFileUnchanged()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep("HTTP 200 OK\n{\"data\":[{\"name\":\"Pr\u00EAt \u6771\u4EAC \uD83D\uDE00\"}]}", "data", "names", out _);
        Assert.Contains("Pr\u00EAt \u6771\u4EAC \uD83D\uDE00", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"names\"}]}"));
        Assert.Contains("Pr\u00EAt \u6771\u4EAC", await Report("csv", "{\"sheets\":[{\"columns\":[\"name\"],\"rows\":[[\"Pr\u00EAt \u6771\u4EAC\"]]}]}"));
    }

    // A scheduled run's answer rests on what its model saw: rows it never saw could still meet the condition it reports on.
    [Theory]
    [InlineData(true, "failed")]
    [InlineData(false, "goal_achieved")]
    public async Task AScheduledRunCannotSucceedOnACutViewOfKeptRows(bool cut, string expected)
    {
        Assert.True(TurnExecution.TryBegin(Guid.NewGuid().ToString(), 101, null, out var turn));
        try
        {
            turn.IsScheduled = true;
            using var context = new ToolExecutionContext(turn.SessionId, 101, default);
            Task<string> Send(string url, CancellationToken _) => Task.FromResult(
                $"HTTP 200 OK\n{{\"value\":[{string.Join(',', Enumerable.Range(0, cut ? 1_200 : 2).Select(index => $"{{\"name\":\"synthetic-{url[1..]}-{index:0000}-{new string('x', 30)}\"}}"))}]}}");
            string[] urls = ["/a", "/b", "/c", "/d"];
            var one = RowKeeper.For("one", 1)!;
            var several = RowKeeper.For("several", urls.Length)!;
            string[] results =
            [
                one.Finish(AzureQueryTools.Crop(await Send("/a", default), "value.Select(v => new { v.name })", null, default, one)),
                several.Finish(await AzureQueryTools.FanOutAsync(urls, "GET", null, "value.Select(v => new { v.name })", Send, default, null, several)),
            ];
            Assert.Equal(["one", "several"], context.KeptRows.Keys.Order());

            foreach (var (index, result) in results.Index())
            {
                turn.ToolEvidence.Clear();
                turn.RecordToolStart(new("call" + index, "QueryAzure", "{}"));
                turn.RecordToolResult(new("call" + index, true, result, null));
                Assert.Equal(expected, JobRunOutcome.Validate(new("goal_achieved", "Synthetic", ["QueryAzure"], null, null), turn, "Synthetic answer", DateTimeOffset.UtcNow).Status);
            }
        }
        finally { turn.ConfirmTerminal(); await turn.FinishAsync(); }
    }

    [Fact]
    public async Task NestedValuesKeepTheirCharacters()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep("HTTP 200 OK\n{\"data\":[{\"tags\":{\"owner\":\"Zoë & Søn's\"}}]}", "data", "tags", out _);
        Assert.Contains("Zoë & Søn's", await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"tags\"}]}"));
    }

    // Each of these characters counted as six, so 5,000 short rows in Japanese were refused as too large for a report.
    [Fact]
    public async Task RowsAreMeasuredInTheirOwnCharacters()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var note = new string('\u8CBB', 100);
        Keep($"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Repeat($"{{\"note\":\"{note}\"}}", 5_000))}]}}", "data.Select(r => new { r.note })", "notes", out var shown);
        Assert.Contains("5000 rows as notes (note)", shown);
        Assert.Contains(note, await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"notes\"}]}"));
    }

    [Fact]
    public void RowsWithADifferentPropertyEachAreNotKept()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Keep($"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Range(0, 2_000).Select(index => $"{{\"property{index}\":1}}"))}]}}", "data", "sparse", out var shown);
        Assert.Contains("Rows not kept for a report: the rows have too many different properties", shown);
        Assert.Empty(turn.KeptRows);
    }

    [Theory]
    [InlineData("vms", "", "give one that selects the file's columns")]
    [InlineData("../vms", "value", "keepAs must be 1 to 40 letters")]
    public async Task ReadsThatCannotKeepTheirRowsAreRefusedBeforeARequest(string name, string query, string reason)
    {
        var tool = new AzureQueryTools(new UserTokens()).Create().Single(function => function.Name == "QueryAzure");
        var result = Assert.IsType<JsonElement>(await tool.InvokeAsync(new AIFunctionArguments { ["url"] = "/subscriptions", ["query"] = query, ["keepAs"] = name })).GetString()!;
        Assert.StartsWith("HTTP 400 BadRequest\n", result);
        Assert.Contains(reason, result);
        Assert.EndsWith("No request was sent.", result);
    }

    [Fact]
    public async Task SeveralResponsesAndSeveralListsEachKeepTheirRows()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        Task<string> Send(string url, CancellationToken _) => Task.FromResult($"HTTP 200 OK\n{{\"value\":[{{\"name\":\"{url[1..]}\",\"cost\":2}}]}}");

        var joined = RowKeeper.For("perUrl", 2)!;
        Assert.Contains("2 rows as perUrl (name, cost)", joined.Finish(await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, "value", Send, default, null, joined)));
        Assert.Equal(["a", "b"], turn.KeptRows["perUrl"].Rows.Select(row => row!["name"]!.GetValue<string>()));

        var combined = RowKeeper.For("views", 1)!;
        var shown = combined.Finish(await AzureQueryTools.FanOutAsync(["/a", "/b"], "GET", null, null, Send, default,
            "new { items = responses.SelectMany(r => r.value).Select(v => new { v.name }), total = responses.Sum(r => r.value.Sum(v => v.cost ?? 0)) }", combined));
        Assert.Contains("2 rows as views.items (name)", shown);
        Assert.Contains("\"total\":4", shown);

        // The totals beside the lists were not kept, although the result was called kept whole.
        Assert.Contains("1 rows as views (total)", shown);
        Assert.Equal(["total", "4"], (await Report("csv", "{\"sheets\":[{\"rowsFrom\":\"views\"}]}")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    // A refused result is not charged to the turn: this one was, so a corrected read could then be refused as too large.
    [Fact]
    public void AResultWithTooManyRowsIsNotKeptAndCostsNothing()
    {
        using var turn = new ToolExecutionContext("kept", 101, default);
        var filler = new string('x', 300);
        var many = $"HTTP 200 OK\n{{\"data\":[{string.Join(',', Enumerable.Repeat($"{{\"name\":\"{filler}\"}}", 5_001))}]}}";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Keep(many, "data", "many", out var shown);
            Assert.Contains("Rows not kept for a report: the result has 5,001 rows and a report holds 5,000", shown);
        }
        Assert.Empty(turn.KeptRows);
        Keep(many, "data.Take(5000)", "many", out var corrected);
        Assert.Contains("5000 rows as many (name)", corrected);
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
        shown = rows.Finish(AzureQueryTools.Crop(response, query, null, default, rows));
    }

    private static async Task<List<string>> WorkbookNotes(string dataJson)
    {
        var text = Assert.IsType<JsonElement>(await new ReportTools(101).Create().Single().InvokeAsync(new AIFunctionArguments { ["format"] = "xlsx", ["dataJson"] = dataJson })).GetString()!;
        using var archive = ZipFile.OpenRead(ArtifactStore.Default.Find(text.Split(':')[1], 101)!.Path);
        using var notes = archive.Entries.Last(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)).Open();
        return [.. XDocument.Load(notes).Descendants().Where(element => element.Name.LocalName == "t").Select(element => element.Value)];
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
