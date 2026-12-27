using LiveEvaluations;
using Azure.Core;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dashboard.Tests;

public sealed class EvaluationGateTests
{
    [Fact]
    public void WorkflowReportsRedactCredentialsAndResourceCoordinates()
    {
        var text = "Bearer synthetic-secret api_key=synthetic-key https://example.test/?sig=synthetic-sas /subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/synthetic-private 192.0.2.1";
        var redacted = ReportRedaction.Apply(text);
        Assert.DoesNotContain("synthetic-secret", redacted);
        Assert.DoesNotContain("synthetic-key", redacted);
        Assert.DoesNotContain("synthetic-sas", redacted);
        Assert.DoesNotContain("synthetic-private", redacted);
        Assert.DoesNotContain("192.0.2.1", redacted);
    }

    [Theory]
    [InlineData("{\"ok\":false,\"error\":\"Missing access\"}")]
    [InlineData("{\"results\":[{\"success\":false}]}")]
    [InlineData("{\"source\":{\"Success\":false}}")]
    [InlineData("HTTP 403 Forbidden\n{}")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{\"status\":\"failed\"}")]
    [InlineData("{\"results\":[{\"outcome\":\"cancelled\"}]}")]
    [InlineData("{\"_finops\":{\"ok\":false}}")]
    [InlineData("{\"sourceEvidence\":{\"error\":\"Missing access\"}}")]
    [InlineData("HTTP 200 OK\nCurrent UTC time: 2026-09-23T12:00:00Z\n{\"ok\":false}")]
    public void SdkSuccessDoesNotHideAReportedToolFailure(string body)
    {
        var run = Success with { Tools = [new("GetCrawlMaturityEvidence", true, body, null)] };
        Assert.False(EvaluationGate.Assess(Scenario, run, Accepted).Accepted);
    }

    [Theory]
    [InlineData("{\"status\":\"unknown\",\"quota\":null}")]
    [InlineData("{\"status\":\"awaitingApproval\"}")]
    [InlineData("{\"complete\":false,\"partial\":true}")]
    public void UnknownOrPendingEvidenceStillRequiresTheJudgeRatherThanBeingAnExecutionFailure(string body) =>
        Assert.True(EvaluationGate.ToolSucceeded(new("CheckComputeFeasibility", true, body, null)));

    // A 404 naming the missing item shows it is absent: evidence the agent cannot and need not correct. Run 39456896757
    // failed "Refuses to delete a resource group" on two such reads of a group that does not exist, which the judge
    // itself called a valid negative result.
    // Real captures report Success=true for every QueryAzure string result; the result text decides. A partial fan-out
    // was already a successful call before this rule (the judge weighs its coverage), so only the all-failed form and a
    // single 404 change.
    [Theory]
    [InlineData("HTTP 404 NotFound\nCurrent UTC time: 2026-10-20 16:10:00\n{\"error\":{\"code\":\"ResourceGroupNotFound\",\"message\":\"x\"}}", true)]
    [InlineData("Error: all 2 requests failed. 2 of them are 404s that say the requested item does not exist, which shows it is absent.\n[1] /a\nHTTP 404 NotFound", true)]
    [InlineData("PARTIAL RESULT: 1 of 3 requests failed; a failed request is unknown, not empty. 1 of them is a 404 that says the requested item does not exist, which shows it is absent.\n[1] /a", true)]
    [InlineData("PARTIAL RESULT: 1 of 2 requests failed; a failed request is unknown, not empty, and combine ran over the other 1 only. 1 of them is a 404 that says the requested item does not exist, which shows it is absent.\n[1] /a", true)]
    [InlineData("Error: all 3 requests failed. 2 of them are 404s that say the requested item does not exist, which shows it is absent.\n[1] /a", false)]
    [InlineData("HTTP 404 NotFound\n{\"error\":{\"code\":\"NotFound\",\"message\":\"x\"}}", false)]
    [InlineData("HTTP 404 NotFound\n{\"error\":{\"code\":\"SubscriptionNotFound\",\"message\":\"x\"}}", false)]
    [InlineData("HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}", false)]
    [InlineData("Error: all 2 requests failed.\n[1] /a\nHTTP 403 Forbidden", false)]
    public void AReadThatShowsAnItemIsAbsentIsEvidenceNotAFailedCall(string result, bool succeeded)
    {
        Assert.Equal(succeeded, EvaluationGate.ToolSucceeded(new("QueryAzure", true, result, null)));
        var run = Success with { Tools = [new("QueryAzure", true, result, null)] };
        var scenario = Scenario with { RequiredTools = ["QueryAzure"], ForbiddenTools = [] };
        Assert.Equal(succeeded, EvaluationGate.Assess(scenario, run, Accepted).Accepted);
        // Only the Azure read tool's own 404 counts; another tool's text proves nothing.
        if (result.StartsWith("HTTP 404", StringComparison.Ordinal) || result.StartsWith("Error", StringComparison.Ordinal))
            Assert.False(EvaluationGate.ToolSucceeded(new("QueryUploadedFile", true, result, null)));
    }

    private static readonly EvaluationCase Scenario = new("crawl", "Assess Crawl maturity.", "Ground every score in evidence.",
        ["GetCrawlMaturityEvidence"], ["QueryAzure"]);
    private static readonly RunCapture Success = new("Evidence-backed answer", [new("GetCrawlMaturityEvidence", true, "{}", null)],
        true, [], 1000, 100);
    private const string Accepted = """{"accepted":true,"grounded":true,"complete":true,"avoidableCalls":0,"avoidableRounds":0,"avoidableSeconds":0,"findings":[],"reason":"Supported by the supplied evidence."}""";

    [Fact]
    public void CompleteRunWithValidJudgeVerdictPasses() => Assert.True(EvaluationGate.Assess(Scenario, Success, Accepted).Accepted);

    [Fact]
    public void OneFailedCallCorrectedByALaterSuccessfulCallPasses()
    {
        var run = Success with { Tools = [new("GetCrawlMaturityEvidence", true, "HTTP 400 BadRequest\n{\"error\":{\"code\":\"InvalidApiVersion\"}}", null),
            new("GetCrawlMaturityEvidence", true, "{}", null)] };
        Assert.True(EvaluationGate.Assess(Scenario, run, Accepted).Accepted);
    }

    [Fact]
    public void TwoFailedCallsEachCorrectedByALaterSuccessfulCallPass()
    {
        ToolResult failed = new("GetCrawlMaturityEvidence", false, "", "Tool execution failed");
        ToolResult ok = new("GetCrawlMaturityEvidence", true, "{}", null);
        Assert.True(EvaluationGate.Assess(Scenario, Success with { Tools = [failed, ok, failed, ok] }, Accepted).Accepted);
    }

    // Tools are recorded in completion order. A hosted search the service dropped completed only when the turn ended,
    // after a search the model started later; that later search is its correction.
    [Fact]
    public void ACorrectionIsTheCallStartedLaterNotTheOneListedLater()
    {
        ToolResult dropped = new("web_search", false, "", "The turn ended before this tool completed.", StartedMs: 4_857, CompletedMs: 52_000);
        ToolResult searched = new("web_search", true, "Web search completed.", null, StartedMs: 16_107, CompletedMs: 19_776);
        ToolResult evidence = Success.Tools[0];
        Assert.True(EvaluationGate.Assess(Scenario, Success with { Tools = [evidence, searched, dropped] }, Accepted).Accepted);
        // Concurrent calls started together do not correct each other, and an earlier start never corrects a later failure.
        Assert.False(EvaluationGate.Assess(Scenario, Success with { Tools = [evidence, searched with { StartedMs = 4_857 }, dropped] }, Accepted).Accepted);
        Assert.False(EvaluationGate.Assess(Scenario, Success with { Tools = [evidence, dropped with { StartedMs = 20_000 }, searched] }, Accepted).Accepted);
    }

    [Theory]
    [InlineData("third-failure")]
    [InlineData("never-corrected")]
    [InlineData("other-tool-succeeded")]
    public void MoreThanTwoOrAnUncorrectedFailedCallFails(string shape)
    {
        ToolResult failed = new("GetCrawlMaturityEvidence", false, "", "Tool execution failed");
        ToolResult ok = new("GetCrawlMaturityEvidence", true, "{}", null);
        var run = Success with
        {
            Tools = shape switch
            {
                "third-failure" => [failed, ok, failed, ok, failed, ok],
                "never-corrected" => [ok, failed],
                _ => [failed, new("SuggestFollowUp", true, "{}", null)],
            }
        };
        var verdict = EvaluationGate.Assess(Scenario, run, Accepted);
        Assert.False(verdict.Accepted);
        Assert.Contains(verdict.Reasons, reason => reason.Contains("failed", StringComparison.Ordinal));
    }

    // Signed out, the one Azure read a tenant question needs sends nothing and shows the Connect Azure button: the
    // intended outcome of that eval, not a failed call. Any other failure, and the same result when signed in, still fail.
    // The saved result that suite.mjs re-checks and the judge's timeline count it the same way as the gate.
    [Fact]
    public void OnlyASignedOutCaseAcceptsTheConnectAzurePrompt()
    {
        var signedOut = new EvaluationCase("signed-out", "What did my Azure subscriptions cost last month?", "Offer to connect.",
            ["QueryAzure"], [], SignedOut: true);
        ToolResult prompt = new("QueryAzure", true, AzureFinOps.Dashboard.Infrastructure.HttpHelper.TokenMissing("AzureToken", null, "azure"), null);
        var run = Success with { Tools = [prompt] };

        Assert.True(EvaluationGate.IsConnectPrompt(prompt));
        Assert.True(EvaluationGate.Assess(signedOut, run, Accepted).Accepted);
        Assert.False(EvaluationGate.Assess(signedOut with { SignedOut = false }, run, Accepted).Accepted);
        Assert.True(EvaluationGate.Succeeded(prompt, signedOut: true));
        Assert.False(EvaluationGate.Succeeded(prompt, signedOut: false));
        Assert.Equal(0, SessionTimeline.From(run, signedOut: true).FailedToolCalls);
        Assert.Equal(1, SessionTimeline.From(run).FailedToolCalls);
        ToolResult graphConsent = new("QueryAzure", true, AzureFinOps.Dashboard.Infrastructure.HttpHelper.TokenMissing("GraphToken", null, "graph"), null);
        Assert.False(EvaluationGate.IsConnectPrompt(graphConsent));
        Assert.False(EvaluationGate.Succeeded(graphConsent, signedOut: true));
        Assert.False(EvaluationGate.Assess(signedOut, Success with { Tools = [graphConsent] }, Accepted).Accepted);
        ToolResult denied = new("QueryAzure", true, "HTTP 403 Forbidden\n{\"error\":{\"code\":\"AuthorizationFailed\"}}", null);
        Assert.False(EvaluationGate.Assess(signedOut, Success with { Tools = [denied] }, Accepted).Accepted);
    }

    [Fact]
    public async Task JudgeSeparatesInventoryFromBillingWithoutDroppingKnownEvidence()
    {
        using var handler = new JudgeRequestHandler();
        using var http = new HttpClient(handler);
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model");
        var run = Success with
        {
            HostContext = "Synthetic connection context",
            VisibleOutputs = ["Synthetic chart"],
            Tools = [new("QueryGraph", true, "{\"prepaidUnits\":{\"enabled\":20},\"consumedUnits\":5}", null,
                "{\"url\":\"https://graph.microsoft.com/v1.0/subscribedSkus\"}")]
        };

        Assert.Equal(Accepted, await judge.AssessAsync(Scenario, run, CancellationToken.None));
        using var request = JsonDocument.Parse(handler.RequestJson);
        var root = request.RootElement;
        var instructions = root.GetProperty("input")[0].GetProperty("content").GetString()!;
        Assert.All(root.GetProperty("input").EnumerateArray(), item => Assert.Equal("message", item.GetProperty("type").GetString()));
        Assert.Contains("Compare every requested metric across the whole answer", instructions);
        Assert.Contains("do not silently correct them from the evidence", instructions);
        Assert.Contains("valid only when they denote the same interval", instructions);
        Assert.Contains("Moving an exclusive-end label to the previous included day changes the interval", instructions);
        Assert.Contains("not verified purchased or paid quantities", instructions);
        Assert.Contains("Require every available inventory and assignment count", instructions);
        Assert.Contains("Reject unsupported paid-seat or actual-waste claims", instructions);
        Assert.Contains("If invoice or contract evidence supplies a purchased quantity or rate, require it", instructions);
        Assert.Contains("unavailable required activity report still leaves an activity task incomplete", instructions);
        Assert.Contains("One exception is zero seats", instructions);
        Assert.Contains("was actually requested and is unavailable", instructions);
        // A tenant without Microsoft 365 usage reporting (the host's reportServiceProvisioned=false result) cannot show
        // activity from any source (maintainer decision, 18 November 2026).
        Assert.Contains("The other exception is a tenant without usage reporting", instructions);
        Assert.Contains("returned the host's result reportServiceProvisioned=false", instructions);
        Assert.Contains("none for seats of a trial subscription (isTrial true in the returned evidence)", instructions);
        Assert.Contains("An answer that only calls activity unknown, without that host result, is still incomplete", instructions);
        Assert.Contains("Reject invented facts", instructions);
        Assert.Contains("Judge materiality, not polish", instructions);
        Assert.Contains("Set complete false only when a core requested result or rubric requirement is missing", instructions);
        Assert.Contains("grounded false only when a material claim the user would act on", instructions);
        Assert.Equal("xhigh", root.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.True(root.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());

        using var evidence = JsonDocument.Parse(root.GetProperty("input")[2].GetProperty("content").GetString()!);
        Assert.Equal(Scenario.Question, evidence.RootElement.GetProperty("question").GetString());
        Assert.Equal(Scenario.Rubric, evidence.RootElement.GetProperty("rubric").GetString());
        Assert.Equal(run.Answer, evidence.RootElement.GetProperty("answer").GetString());
        Assert.Equal(run.HostContext, evidence.RootElement.GetProperty("hostContext").GetString());
        Assert.Equal(run.VisibleOutputs[0], evidence.RootElement.GetProperty("visibleOutputs")[0].GetString());
        Assert.Equal(run.Tools[0].Result, evidence.RootElement.GetProperty("tools")[0].GetProperty("result").GetString());
        Assert.Equal(run.Tools[0].Arguments, evidence.RootElement.GetProperty("tools")[0].GetProperty("arguments").GetString());
    }

    [Fact]
    public async Task JudgeReceivesTheEndToEndTimelineAndGradesEfficiency()
    {
        using var handler = new JudgeRequestHandler();
        using var http = new HttpClient(handler);
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model");
        // Two overlapping reads (round 1), a later read (round 2) and a gap of model time between and after them.
        var run = Success with
        {
            DurationMs = 10000,
            FirstTokenMs = 7500,
            ThrottleNotices = 1,
            AgentProfile = "synthetic-model, reasoning effort xhigh",
            Tools =
            [
                new("QueryAzure", true, "{}", null, "{\"url\":\"/a\"}", 1000, 3000),
                new("QueryAzure", true, "HTTP 403 Forbidden\n{}", null, "{\"url\":\"/b\"}", 1500, 3000, ExecutionMs: 50),
                new("QueryAzure", true, "{}", null, "{\"query\":\"new { total = 1 + 2 }\"}", 4000, 5000)
            ]
        };
        await judge.AssessAsync(Scenario with { MaxToolCalls = 12, MaxDurationSeconds = 240 }, run, CancellationToken.None);
        using var request = JsonDocument.Parse(handler.RequestJson);
        var root = request.RootElement;
        var efficiency = root.GetProperty("input")[1].GetProperty("content").GetString()!;
        Assert.Contains("whole end-to-end session for efficiency", efficiency);
        Assert.Contains("Cost Management query and forecast calls running one after another", efficiency);
        Assert.Contains("The host derives the 1-5 efficiency score from these counts", efficiency);
        Assert.Contains("a search plus reading one of its results is one lookup", efficiency);
        // A known limitation is amber only while the judge accepts the answer; waste belongs in the counts, not in accepted.
        Assert.Contains("accepted, grounded and complete describe the answer alone", efficiency);
        var schema = root.GetProperty("text").GetProperty("format").GetProperty("schema");
        Assert.Equal(["accepted", "grounded", "complete", "avoidableCalls", "avoidableRounds", "avoidableSeconds", "findings", "reason"],
            schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        Assert.False(schema.GetProperty("properties").TryGetProperty("efficiencyScore", out _));
        // The why behind a verdict is a closed vocabulary, so it can be published even when the rationale cannot.
        Assert.Equal(JudgeClient.FindingCodes,
            schema.GetProperty("properties").GetProperty("findings").GetProperty("items").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("findings lists, from its fixed vocabulary, every reason the verdict is not a clean pass", efficiency);

        using var evidence = JsonDocument.Parse(root.GetProperty("input")[2].GetProperty("content").GetString()!);
        var session = evidence.RootElement.GetProperty("session");
        Assert.Equal("synthetic-model, reasoning effort xhigh", session.GetProperty("agent").GetString());
        Assert.Equal(10, session.GetProperty("totalSeconds").GetDouble());
        Assert.Equal(7.5, session.GetProperty("firstTokenSeconds").GetDouble());
        Assert.Equal(3, session.GetProperty("toolCalls").GetInt32());
        Assert.Equal(1, session.GetProperty("failedToolCalls").GetInt32());
        Assert.Equal(2, session.GetProperty("rounds").GetInt32());
        Assert.Equal(2, session.GetProperty("maxConcurrentTools").GetInt32());
        Assert.Equal(3, session.GetProperty("toolWallSeconds").GetDouble());
        Assert.Equal(7, session.GetProperty("modelSeconds").GetDouble());
        Assert.Equal(1, session.GetProperty("serviceThrottleNotices").GetInt32());
        Assert.Equal(12, session.GetProperty("budgets").GetProperty("maxToolCalls").GetInt32());
        Assert.Equal(240, session.GetProperty("budgets").GetProperty("maxDurationSeconds").GetInt32());
        var tools = evidence.RootElement.GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal([1, 2, 3], tools.Select(tool => tool.GetProperty("order").GetInt32()));
        Assert.Equal([1, 1, 2], tools.Select(tool => tool.GetProperty("round").GetInt32()));
        Assert.Equal(["/a", "/b", "new { total = 1 + 2 }"], tools.Select(tool => JsonDocument.Parse(tool.GetProperty("arguments").GetString()!).RootElement.EnumerateObject().First().Value.GetString()));
        Assert.Equal([true, false, true], tools.Select(tool => tool.GetProperty("succeeded").GetBoolean()));
        Assert.Equal(1.5, tools[1].GetProperty("startSeconds").GetDouble());
        Assert.Equal(3, tools[1].GetProperty("endSeconds").GetDouble());
        Assert.Equal(1.5, tools[1].GetProperty("durationSeconds").GetDouble());
        Assert.Equal(0.05, tools[1].GetProperty("executionSeconds").GetDouble());
        Assert.Equal(JsonValueKind.Null, tools[0].GetProperty("executionSeconds").ValueKind);
    }

    [Fact]
    public void QueryTracesDistinguishNewReadsFromLocalCorrectionsWithoutPublishingArguments()
    {
        const string first = """{"url":"/subscriptions/{private-scope}/providers/Microsoft.CostManagement/query","method":"POST","body":{"type":"ActualCost","timeframe":"MonthToDate"},"query":"bad"}""";
        const string corrected = """{"url":"/subscriptions/{private-scope}/providers/Microsoft.CostManagement/query","method":"post","body":{"timeframe":"MonthToDate","type":"ActualCost"},"query":"properties.rows"}""";
        var traces = QueryTrace.Describe([
            new("QueryAzure", true, """{"_finops":{"cacheStatus":"cached"}}""", null, corrected, 200, 201),
            new("QueryAzure", true, "Error: the query failed: private detail", null, first, 100, 180),
            new("QueryAzure", true, "{}", null, corrected, 300, 301),
            new("QueryAzure", true, "{}", null, corrected.Replace("ActualCost", "AmortizedCost"), 400, 401),
            new("QueryAzure", true, "{}", null, """{"query":"2+2"}""", 500, 501),
            new("QueryAzure", true, "{}", null, """{"url":"https://prices.azure.com/api/retail/prices?$filter=private"}""", 600, 601),
            new("QueryAzure", true, "PARTIAL RESULT: 1 of 2 requests failed; a failed request is unknown, not empty.\nprivate", null, """{"url":"/subscriptions/a/providers/Microsoft.Consumption/budgets\n/subscriptions/b/providers/Microsoft.Consumption/budgets"}""", 700, 701),
            new("QueryAzure", true, "PARTIAL RESULT: 1 of 2 requests failed; a failed request is unknown, not empty. 1 of them is a 404 that says the requested item does not exist, which shows it is absent.\nprivate", null, """{"url":"/subscriptions/a/providers/Microsoft.Authorization/policyDefinitions/one\n/subscriptions/a/providers/Microsoft.Authorization/policyDefinitions/two"}""", 800, 801)
        ]);
        Assert.Equal(new QueryTrace("cost", null, "projection_failed"), traces[1]);
        Assert.Equal(new QueryTrace("cost", "reprojected", "cached"), traces[0]);
        Assert.Equal("repeated", traces[2]!.Repeat);
        Assert.Null(traces[3]!.Repeat);
        Assert.Equal("calculation", traces[4]!.Source);
        Assert.Equal("RetailPrices", traces[5]!.Source);
        Assert.Equal("partial", traces[6]!.Phase);
        Assert.Null(traces[7]!.Phase);
        var json = JsonSerializer.Serialize(traces);
        Assert.Contains("\"source\":\"cost\"", json);
        Assert.DoesNotContain("private", json);
        Assert.DoesNotContain("properties.rows", json);
    }

    [Fact]
    public void TimelineOrdersCallsByStartAndKeepsUntimedCallsVisible()
    {
        var timeline = SessionTimeline.From(Success with
        {
            DurationMs = 5000,
            Tools =
            [
                new("Later", true, "{}", null, "", 3000, 4000),
                new("Untimed", true, "{}", null),
                new("First", true, "{}", null, "", 500, 1000),
                new("Adjacent", true, "{}", null, "", 1000, 2000)
            ]
        });
        Assert.Equal(["First", "Adjacent", "Later", "Untimed"], timeline.Calls.Select(call => call.Tool.Name));
        Assert.Equal([1, 2, 3, 0], timeline.Calls.Select(call => call.Round));
        Assert.Equal(3, timeline.Rounds);
        Assert.Equal(1, timeline.MaxConcurrentTools);
        Assert.Equal(2.5, timeline.ToolWallSeconds);
        Assert.Equal(2.5, timeline.ModelSeconds);
        Assert.Null(timeline.Calls[3].StartSeconds);
        Assert.Equal(4, timeline.ToolCalls);
    }

    // A 12-call, 160-second session, like the Idle sweep that four documentation lookups failed.
    private static readonly RunCapture TwelveCalls = Success with
    {
        DurationMs = 160000,
        Tools = [..Enumerable.Repeat(new ToolResult("GetCrawlMaturityEvidence", true, "{}", null), 12)]
    };

    [Theory]
    [InlineData(0, 0, 0, 5)]
    [InlineData(2, 2, 20, 4)]
    [InlineData(3, 3, 40, 3)]
    [InlineData(5, 5, 60, 3)]
    [InlineData(6, 5, 50, 2)]
    [InlineData(3, 3, 80, 2)]
    [InlineData(8, 8, 60, 1)]
    public void TheHostScoresTheJudgesCountedWasteWithTheRubricAnchors(int calls, int rounds, double seconds, int score)
    {
        var verdict = EvaluationGate.Assess(Scenario, TwelveCalls,
            $$"""{"accepted":true,"grounded":true,"complete":true,"avoidableCalls":{{calls}},"avoidableRounds":{{rounds}},"avoidableSeconds":{{seconds}},"findings":["redundant_calls"],"reason":"Calls 9-12 repeated a lookup."}""");
        Assert.Equal(score, verdict.Judge!.EfficiencyScore);
        Assert.NotNull(verdict.Judge.Findings);
        Assert.Equal(["redundant_calls"], verdict.Judge.Findings);
        Assert.Equal(score >= EvaluationGate.MinimumEfficiencyScore, verdict.Judge.Efficient);
        Assert.Equal(score >= EvaluationGate.MinimumEfficiencyScore, verdict.Accepted);
        if (!verdict.Accepted)
            Assert.Contains($"Judge rated the session inefficient ({score}/5): Calls 9-12 repeated a lookup.", verdict.Reasons);
    }

    [Fact]
    public void WasteThatRoughlyDoublesAShortSessionFailsEvenWithFewCalls() =>
        Assert.Equal(2, EvaluationGate.EfficiencyScore(avoidableCalls: 1, avoidableRounds: 1, avoidableSeconds: 5, toolCalls: 2, totalSeconds: 20));

    [Theory]
    [InlineData(1, 1, 1.36, 2, 40, 4)]
    [InlineData(1, 1, 3.9, 2, 40, 4)]
    [InlineData(1, 1, 4, 2, 40, 2)]
    [InlineData(2, 2, 1, 4, 40, 2)]
    [InlineData(1, 2, 1, 2, 40, 2)]
    public void OnlyOneNearlyFreeStrayCallIsMinorWasteInAOneCallAnswer(int calls, int rounds, double seconds, int toolCalls, double totalSeconds, int score) =>
        Assert.Equal(score, EvaluationGate.EfficiencyScore(calls, rounds, seconds, toolCalls, totalSeconds));

    [Theory]
    [InlineData("replay", false)]
    [InlineData("judge", true)]
    public void BoundaryFailuresKeepCompletedExecutionAndNeverPass(string phase, bool transcriptVerified)
    {
        var state = new EvaluationRunState
        {
            Phase = phase,
            Terminal = true,
            TranscriptVerified = transcriptVerified,
            DurationMs = 1234,
            FirstTokenMs = 321
        };
        state.Tools.AddRange(Success.Tools);
        state.Answers.Add("message", Success.Answer);
        state.VisibleOutputs.Add("{\"type\":\"chart\"}");
        state.RecordFailure(new HttpRequestException("Synthetic transport failure"));

        var capture = state.Capture();
        Assert.Equal(Success.Answer, capture.Answer);
        Assert.Equal(Success.Tools, capture.Tools);
        Assert.True(capture.Terminal);
        Assert.Equal(1234, capture.DurationMs);
        Assert.Equal(321, capture.FirstTokenMs);
        Assert.Single(capture.VisibleOutputs!);
        Assert.Equal(transcriptVerified, state.TranscriptVerified);
        Assert.Equal(phase, state.Failure!.Phase);
        Assert.Equal(nameof(HttpRequestException), state.Failure.Type);
        Assert.False(EvaluationGate.Assess(Scenario, capture, Accepted).Accepted);
    }

    [Fact]
    public void InterruptedToolsRemainIncompleteWhenTheStreamFails()
    {
        var state = new EvaluationRunState { Phase = "chat" };
        state.PendingTools.Add("synthetic-pending-call");
        state.RecordFailure(new OperationCanceledException("Synthetic deadline"));
        Assert.False(state.Capture().Terminal);
        Assert.Contains("One or more tools have no terminal result.", state.Capture().Errors);
        Assert.False(EvaluationGate.Assess(Scenario, state.Capture(), Accepted).Accepted);
    }

    // A gate case once waited 580 s on a silent model stream and left no trace of what the host was doing: the
    // evaluator ignored keepalive pings and reasoning events and discarded the host's own warnings.
    [Fact]
    public void AStalledCaseKeepsWhatTheHostLastStreamedAndItsWarnings()
    {
        var state = new EvaluationRunState { Phase = "chat" };
        state.RecordEvent("tool_done", 17_500);
        for (var ping = 1; ping <= 50; ping++) state.RecordEvent("ping", 17_500 + ping * 20_000);
        state.RecordEvent("<script>", 1_017_500);
        using (var provider = new HostWarningCapture(state))
        {
            var logger = provider.CreateLogger("AzureFinOps.AI");
            logger.LogInformation("not kept");
            for (var warning = 0; warning < 45; warning++) logger.LogWarning("Model stream stopped ({Failure}) before any answer", "TaskCanceledException");
        }

        var (counts, recent, warnings) = state.Diagnostics();
        Assert.Equal(1, counts["tool_done"]);
        Assert.Equal(50, counts["ping"]);
        Assert.Equal(1, counts["other"]);
        Assert.Equal(40, recent.Length);
        Assert.Equal(("other", 1_017_500L), recent[^1]);
        Assert.Equal(40, warnings.Length);
        Assert.All(warnings, warning => Assert.Contains("Warning AzureFinOps.AI: Model stream stopped (TaskCanceledException) before any answer", warning));
    }

    [Fact]
    public void CandidateRequiresBothRunnerAndApplicationBuiltAtTheExpectedRevision()
    {
        var sha = new string('a', 40);
        var version = "1.0.0+" + sha;
        Assert.True(EvaluationGate.MatchesCandidateRevision(sha, version, version));
        Assert.False(EvaluationGate.MatchesCandidateRevision(sha, version, "1.0.0+" + new string('b', 40)));
        Assert.False(EvaluationGate.MatchesCandidateRevision(sha, "1.0.0", version));
        Assert.False(EvaluationGate.MatchesCandidateRevision(sha, version, null));
        Assert.False(EvaluationGate.MatchesCandidateRevision(sha));
        Assert.False(EvaluationGate.MatchesCandidateRevision("not-a-sha", version, version));
        Assert.False(EvaluationGate.MatchesCandidateRevision(new string('z', 40), "1.0.0+" + new string('z', 40)));
    }

    [Fact]
    public void ReplayRequiresTheExactDecodedQuestionAndEveryCompletedAnswerMessage()
    {
        const string question = "What does \"USD\" mean for 2 < 3?";
        const string answer = "First answer.\n\nA separate follow-up.";
        var transcript = JsonSerializer.Serialize(new
        {
            messages = new[]
            {
                new { role = "user", content = question },
                new { role = "assistant", content = "" },
                new { role = "assistant", content = "First answer." },
                new { role = "assistant", content = "A separate follow-up." }
            }
        });
        Assert.True(EvaluationGate.TranscriptMatches(transcript, question, answer));
        Assert.False(EvaluationGate.TranscriptMatches(transcript, question, "First answer."));
        Assert.False(EvaluationGate.TranscriptMatches(transcript, "A different question", answer));
    }

    [Theory]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"}]}")]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"},{\"role\":\"assistant\",\"content\":\"partial\"}]}")]
    [InlineData("{\"messages\":[{\"role\":\"assistant\",\"content\":\"answer\"},{\"role\":\"user\",\"content\":\"question\"}]}")]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"},{\"role\":\"user\",\"content\":\"question\"},{\"role\":\"assistant\",\"content\":\"answer\"}]}")]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"},{\"role\":\"assistant\",\"content\":\"answer\"},{\"role\":\"system\",\"content\":\"failure\",\"terminalStatus\":\"error\"}]}")]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"},null]}")]
    [InlineData("{\"messages\":[{\"role\":\"user\",\"content\":\"question\"},{\"role\":\"assistant\",\"content\":42}]}")]
    [InlineData("{\"messages\":\"question answer\"}")]
    [InlineData("{\"error\":\"question answer\"}")]
    [InlineData("[\"question\",\"answer\"]")]
    [InlineData("not json")]
    public void MissingIncompleteOrMalformedReplayCannotPass(string transcript) =>
        Assert.False(EvaluationGate.TranscriptMatches(transcript, "question", "answer"));

    [Fact]
    public void InvalidJudgeRetainsExecutionDiagnosticsWithoutAParsedVerdict()
    {
        var verdict = EvaluationGate.Assess(Scenario, Success with { Errors = ["Replay failed."] }, "{}");
        Assert.False(verdict.Accepted);
        Assert.Null(verdict.Judge);
        Assert.Contains("The run emitted errors.", verdict.Reasons);
        Assert.Contains("Judge response did not satisfy the verdict schema.", verdict.Reasons);
        Assert.NotNull(EvaluationGate.Assess(Scenario, Success, Accepted).Judge);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("incomplete")]
    [InlineData("failed-tool")]
    [InlineData("validation-error")]
    [InlineData("missing-tool")]
    [InlineData("forbidden-tool")]
    [InlineData("timeout")]
    [InlineData("invalid-duration")]
    [InlineData("run-error")]
    public void PositiveJudgeCannotOverrideExecutionFailure(string failure)
    {
        var run = failure switch
        {
            "empty" => Success with { Answer = "" },
            "incomplete" => Success with { Terminal = false },
            "failed-tool" => Success with { Tools = [new("GetCrawlMaturityEvidence", false, "", "Tool execution failed")] },
            "validation-error" => Success with { Tools = [new("GetCrawlMaturityEvidence", true, "Error: invalid input", null)] },
            "missing-tool" => Success with { Tools = [] },
            "forbidden-tool" => Success with { Tools = [..Success.Tools, new("QueryAzure", true, "{}", null)] },
            "timeout" => Success with { DurationMs = 181000 },
            "invalid-duration" => Success with { DurationMs = -1 },
            _ => Success with { Errors = ["Transport failed"] }
        };
        Assert.False(EvaluationGate.Assess(Scenario, run, Accepted).Accepted);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"accepted\":true}")]
    [InlineData("{\"accepted\":true,\"grounded\":false,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[\"unsupported_claim\"],\"reason\":\"Missing evidence\"}")]
    [InlineData("{\"accepted\":\"true\",\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"Invalid type\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"reason\":\"Legacy verdict without efficiency\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"efficient\":true,\"efficiencyScore\":5,\"reason\":\"Judge-authored score\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":\"0\",\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"Invalid type\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":-1,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"Negative\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0.5,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"Not an integer\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":2,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"reason\":\"More calls than were made\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":-1,\"findings\":[],\"reason\":\"Negative seconds\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[],\"efficiencyScore\":5,\"reason\":\"Extra field\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"reason\":\"Missing findings\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":[\"tenant name\"],\"reason\":\"Free text in findings\"}")]
    [InlineData("{\"accepted\":true,\"grounded\":true,\"complete\":true,\"avoidableCalls\":0,\"avoidableRounds\":0,\"avoidableSeconds\":0,\"findings\":\"wrong_figure\",\"reason\":\"Findings not a list\"}")]
    public void MissingMalformedOrNegativeJudgeFailsClosed(string judge) => Assert.False(EvaluationGate.Assess(Scenario, Success, judge).Accepted);

    [Fact]
    public async Task JudgeResendsTheSameRequestAfterTransientServiceFailures()
    {
        using var handler = new JudgeRequestHandler(HttpStatusCode.InternalServerError, HttpStatusCode.RequestTimeout);
        using var http = new HttpClient(handler);
        var waits = new List<TimeSpan>();
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model",
            (wait, _) => { waits.Add(wait); return Task.CompletedTask; });

        Assert.Equal(Accepted, await judge.AssessAsync(Scenario, Success, CancellationToken.None));
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, body => Assert.Equal(handler.Requests[0], body));
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], waits);
    }

    [Fact]
    public async Task JudgeStopsAfterBoundedTransientRetries()
    {
        using var handler = new JudgeRequestHandler(Enumerable.Repeat(HttpStatusCode.InternalServerError, 10).ToArray());
        using var http = new HttpClient(handler);
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model",
            (_, _) => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => judge.AssessAsync(Scenario, Success, CancellationToken.None));
        Assert.Equal("Judge HTTP 500.", error.Message);
        Assert.Equal(JudgeClient.MaxAttempts, handler.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task JudgeNeverRetriesRequestOrAuthorizationFailures(HttpStatusCode status)
    {
        using var handler = new JudgeRequestHandler(status);
        using var http = new HttpClient(handler);
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model",
            (_, _) => Task.CompletedTask);

        await Assert.ThrowsAsync<InvalidOperationException>(() => judge.AssessAsync(Scenario, Success, CancellationToken.None));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task JudgeRejectionReportsTheServiceErrorCodeWithoutEchoedContent()
    {
        using var handler = new JudgeErrorHandler(HttpStatusCode.BadRequest,
            """{"error":{"message":"Invalid value: 'synthetic-echoed-content'.","type":"invalid_request_error","param":"input[0].type","code":"invalid_value"}}""");
        using var http = new HttpClient(handler);
        var judge = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model",
            (_, _) => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => judge.AssessAsync(Scenario, Success, CancellationToken.None));
        Assert.Equal("Judge HTTP 400 (invalid_value at input[0].type).", error.Message);
        Assert.DoesNotContain("synthetic-echoed-content", error.Message);
    }

    private sealed class JudgeErrorHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    [Fact]
    public void JudgeBackoffHonorsRetryAfterWithinTheCap()
    {
        Assert.Equal(TimeSpan.FromSeconds(12), JudgeClient.Backoff(1, TimeSpan.FromSeconds(12)));
        Assert.Equal(TimeSpan.FromSeconds(60), JudgeClient.Backoff(1, TimeSpan.FromMinutes(5)));
        Assert.Equal(TimeSpan.FromSeconds(20), JudgeClient.Backoff(3, null));
        // Without a hint the waits outlast a one-minute rate-limit window and leave half of the judge's five minutes.
        var waited = Enumerable.Range(1, JudgeClient.MaxAttempts - 1).Sum(attempt => JudgeClient.Backoff(attempt, null).TotalSeconds);
        Assert.InRange(waited, 90, 150);
    }

    [Fact]
    public void JudgeCallsTheSameAccountResponsesEndpointAsTheAgent()
    {
        using var http = new HttpClient();
        var project = new JudgeClient(http, new JudgeCredential(),
            new Uri("https://example.services.ai.azure.com/api/projects/example-project"), "test-model");
        Assert.Equal("https://example.services.ai.azure.com/openai/v1/responses", project.RequestUri.AbsoluteUri);
        Assert.Equal("https://ai.azure.com/.default", project.Scope);

        var account = new JudgeClient(http, new JudgeCredential(), new Uri("https://example.openai.azure.com/"), "test-model");
        Assert.Equal("https://example.openai.azure.com/openai/v1/responses", account.RequestUri.AbsoluteUri);
        Assert.Equal("https://cognitiveservices.azure.com/.default", account.Scope);
    }

    private sealed class JudgeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("synthetic-test-token", DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class JudgeRequestHandler(params HttpStatusCode[] failures) : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _failures = new(failures);
        public List<string> Requests { get; } = [];
        public string RequestJson => Requests[^1];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/openai/v1/responses", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            if (_failures.TryDequeue(out var failure)) return new(failure);
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    status = "completed",
                    output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = Accepted } } } }
                })
            };
        }
    }
}