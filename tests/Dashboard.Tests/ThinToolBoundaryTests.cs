using System.Text.Json;
using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.AI.Tools;

namespace Dashboard.Tests;

public sealed class ThinToolBoundaryTests
{
    private const string UnknownTenant = """
        HTTP 404 NotFound
        Current UTC time: 2026-09-25 20:20:56
        {"error":{"code":"UnknownError","message":"{\"error\":{\"code\":\"UnknownTenantId\",\"message\":\"We do not recognize this tenant ID.\"}}"}}
        """;

    [Fact]
    public void UnprovisionedReportServiceIsADeterminateResult()
    {
        const string path = "/v1.0/copilot/reports/getMicrosoft365CopilotUsageUserDetail(period='D30')";
        Assert.True(AzureQueryTools.IsReportServiceAbsent(path, UnknownTenant));

        var result = AzureQueryTools.ReportServiceAbsent(UnknownTenant, null);
        var lines = result.Split('\n');
        Assert.Equal("HTTP 200 OK", lines[0].Trim());
        Assert.Equal("Current UTC time: 2026-09-25 20:20:56", lines[1].Trim());
        using var json = JsonDocument.Parse(lines[2]);
        Assert.False(json.RootElement.GetProperty("reportServiceProvisioned").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("error", out _));
        Assert.True(EvidenceInspector.Inspect(result).Success);
    }

    [Theory]
    [InlineData("/v1.0/users", "HTTP 404 NotFound\n{\"error\":{\"code\":\"UnknownTenantId\"}}")]
    [InlineData("/v1.0/reports/getOffice365ActiveUserDetail(period='D30')", "HTTP 404 NotFound\n{\"error\":{\"code\":\"ResourceNotFound\"}}")]
    [InlineData("/v1.0/reports/getOffice365ActiveUserDetail(period='D30')", "HTTP 403 Forbidden\n{\"error\":{\"code\":\"UnknownTenantId\"}}")]
    public void OtherFailuresStayFailures(string path, string result) =>
        Assert.False(AzureQueryTools.IsReportServiceAbsent(path, result));

    [Fact]
    public void JsonObjectForStringParameterIsPassedAsRawJson()
    {
        using var schema = JsonDocument.Parse("""{"properties":{"queryJson":{"type":"string"},"limit":{"type":"string"}}}""");
        using var argument = JsonDocument.Parse("""{"mode":"query","path":"$.value[*]"}""");
        var arguments = new Microsoft.Extensions.AI.AIFunctionArguments
        {
            ["queryJson"] = argument.RootElement.Clone(),
            ["limit"] = JsonDocument.Parse("5").RootElement.Clone(),
        };
        ModelJson.CoerceScalarStrings(schema.RootElement, arguments);
        Assert.Equal("""{"mode":"query","path":"$.value[*]"}""", arguments["queryJson"]);
        Assert.Equal("5", arguments["limit"]);
    }

    [Fact]
    public void ACallEnvelopeNamingTheInvokedToolIsUnwrapped()
    {
        using var envelope = JsonDocument.Parse("""{"resultId":"abc","queryJson":"{\"path\":\"$\"}"}""");
        var arguments = new Microsoft.Extensions.AI.AIFunctionArguments
        {
            ["recipient_name"] = "functions.QueryUploadedFile",
            ["parameters"] = envelope.RootElement.Clone(),
        };
        ModelJson.UnwrapCallEnvelope("QueryUploadedFile", arguments);
        Assert.Equal(["queryJson", "resultId"], arguments.Keys.Order());
        Assert.Equal("abc", ((JsonElement)arguments["resultId"]!).GetString());

        var stringified = new Microsoft.Extensions.AI.AIFunctionArguments
        {
            ["recipient_name"] = JsonDocument.Parse("\"QueryUploadedFile\"").RootElement.Clone(),
            ["parameters"] = """{"resultId":"abc"}""",
        };
        ModelJson.UnwrapCallEnvelope("QueryUploadedFile", stringified);
        Assert.Equal(["resultId"], stringified.Keys);
    }

    [Theory]
    [InlineData("functions.QueryAzure")]
    [InlineData("functions.QueryUploadedFile.extra")]
    [InlineData("")]
    public void EnvelopesForOtherToolsOrWithExtraKeysAreLeftForBindingToReject(string recipient)
    {
        var arguments = new Microsoft.Extensions.AI.AIFunctionArguments
        {
            ["recipient_name"] = recipient,
            ["parameters"] = JsonDocument.Parse("""{"resultId":"abc"}""").RootElement.Clone(),
        };
        ModelJson.UnwrapCallEnvelope("QueryUploadedFile", arguments);
        Assert.True(arguments.ContainsKey("recipient_name"));

        var extra = new Microsoft.Extensions.AI.AIFunctionArguments
        {
            ["recipient_name"] = "functions.QueryUploadedFile",
            ["parameters"] = JsonDocument.Parse("""{"resultId":"abc"}""").RootElement.Clone(),
            ["resultId"] = "other",
        };
        ModelJson.UnwrapCallEnvelope("QueryUploadedFile", extra);
        Assert.Equal("other", extra["resultId"]);
        Assert.True(extra.ContainsKey("parameters"));
    }

    [Fact]
    public void ScoresAreReadAsJsonWithoutRepair()
    {
        const string item = """[{"id":"tagging","label":"Tagging","status":"observed","evidenceCoverage":"complete","score":3,"detail":"45% tagged"}]""";
        Assert.NotNull(ScoreTools.NormalizeScores(item));
        Assert.Equal(ScoreTools.NormalizeScores(item), ScoreTools.NormalizeScores(" " + item + "\n"));
        Assert.Equal(ScoreTools.NormalizeScores(item), ScoreTools.NormalizeScores(ModelJson.Text(JsonDocument.Parse(item).RootElement)));
        Assert.Null(ScoreTools.NormalizeScores(item + "}"));
        Assert.Null(ScoreTools.NormalizeScores(item[..^1]));
        Assert.Null(ScoreTools.NormalizeScores(item + "x"));
        Assert.Null(ScoreTools.NormalizeScores("""{"id":"tagging"}"""));
        Assert.Null(ScoreTools.NormalizeScores(
            """[{"id":"tagging","label":"Tagging","status":"observed","evidenceCoverage":"partial","score":0,"detail":"One scope checked"}]"""));
        Assert.Null(ScoreTools.NormalizeScores(item, ["tagging", "budgets"]));
        Assert.Null(ScoreTools.NormalizeScores(item.Replace("observed", "unknown").Replace("complete", "partial")));
        Assert.NotNull(ScoreTools.NormalizeScores(item.Replace("observed", "unknown").Replace("complete", "none").Replace(":3", ":null"), ["tagging"]));
    }

    // One unread dimension must not cost the user the scores of the others.
    [Fact]
    public void ALevelWithAnUncheckedDimensionIsStillScored()
    {
        const string scores = """
            [{"id":"tagging","label":"Tagging","status":"observed","evidenceCoverage":"complete","score":3,"detail":"45% tagged"},
             {"id":"budgets","label":"Budgets","status":"unknown","evidenceCoverage":"partial","score":null,"detail":"Resource-group budgets not checked"}]
            """;
        using var normalized = JsonDocument.Parse(ScoreTools.NormalizeScores(scores, ["budgets", "tagging"])!);
        var budgets = normalized.RootElement.EnumerateArray().Single(item => item.GetProperty("id").GetString() == "budgets");
        Assert.Equal(JsonValueKind.Null, budgets.GetProperty("score").ValueKind);
        Assert.Equal(3, normalized.RootElement[0].GetProperty("score").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"USD":12,"EUR":null}""")]
    [InlineData("""{"USD":"unknown"}""")]
    [InlineData("""{"":0}""")]
    public void AiSpendWithoutAGpuFindingDoesNotScoreOrLoseTheOtherRunDimensions(string? gpu)
    {
        string[] ids = ["execreporting", "chargeback", "uniteconomics", "anomaly", "allocation", "aicost"];
        var scores = JsonSerializer.SerializeToNode(ids.Select(id =>
            new { id, label = id, score = 3, status = "observed", evidenceCoverage = "complete", detail = "Checked" }))!.AsArray();
        scores[^1]!["detail"] = "Foundry EUR 80, PAYG only";
        if (gpu is not null) scores[^1]!["gpuCost"] = JsonNode.Parse(gpu);

        using var normalized = JsonDocument.Parse(ScoreTools.NormalizeScores(scores.ToJsonString(), ids)!);
        var card = normalized.RootElement.EnumerateArray().ToArray();
        Assert.Equal(ids, card.Select(row => row.GetProperty("id").GetString()));
        Assert.All(card[..^1], row => Assert.Equal(3, row.GetProperty("score").GetInt32()));
        Assert.Equal("unknown", card[^1].GetProperty("status").GetString());
        Assert.Equal("partial", card[^1].GetProperty("evidenceCoverage").GetString());
        Assert.Equal(JsonValueKind.Null, card[^1].GetProperty("score").ValueKind);
        Assert.Contains("Foundry EUR 80", card[^1].GetProperty("detail").GetString());
        Assert.Contains("GPU: unknown", card[^1].GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("""{"EUR":12.45,"USD":0}""", "GPU: EUR 12.45, USD 0")]
    [InlineData("\"noCharges\"", "GPU: no charges returned")]
    public void GpuAmountsAndAnEmptyBillingResultStayDistinctOnTheCard(string gpu, string finding)
    {
        var scores = $$$"""
            [{"id":"aicost","label":"AI / GPU","score":2,"status":"observed","evidenceCoverage":"complete","detail":"Foundry EUR 80","gpuCost":{{{gpu}}}}]
            """;
        using var normalized = JsonDocument.Parse(ScoreTools.NormalizeScores(scores, ["aicost"])!);
        var ai = normalized.RootElement[0];
        Assert.Equal(2, ai.GetProperty("score").GetInt32());
        Assert.Contains(finding, ai.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("""{"EUR":12.45}""", "EUR 12.45")]
    [InlineData("\"noCharges\"", "no charges returned")]
    public void AnUnreadAiCheckKeepsTheGpuFindingWithoutScoringTheDimension(string gpu, string finding)
    {
        var scores = $$$"""
            [{"id":"aicost","label":"AI / GPU","score":null,"status":"unknown","evidenceCoverage":"partial","detail":"Foundry billing unavailable","gpuCost":{{{gpu}}}}]
            """;
        using var normalized = JsonDocument.Parse(ScoreTools.NormalizeScores(scores, ["aicost"])!);
        var ai = normalized.RootElement[0];
        Assert.Equal("unknown", ai.GetProperty("status").GetString());
        Assert.Equal("partial", ai.GetProperty("evidenceCoverage").GetString());
        Assert.Equal(JsonValueKind.Null, ai.GetProperty("score").ValueKind);
        Assert.Equal($"Foundry billing unavailable; GPU: {finding}", ai.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("null", "complete", "unknown")]
    [InlineData("\"noCharges\"", "partial", "unknown")]
    [InlineData("\"noCharges\"", "complete", "notApplicable")]
    public void AnAbsentWorkloadRequiresACompleteGpuCheck(string gpu, string coverage, string expected)
    {
        var scores = $$$"""
            [{"id":"aicost","label":"AI / GPU","score":null,"status":"notApplicable","evidenceCoverage":"{{{coverage}}}","detail":"No AI accounts","gpuCost":{{{gpu}}}}]
            """;
        using var normalized = JsonDocument.Parse(ScoreTools.NormalizeScores(scores)!);
        Assert.Equal(expected, normalized.RootElement[0].GetProperty("status").GetString());
    }
}