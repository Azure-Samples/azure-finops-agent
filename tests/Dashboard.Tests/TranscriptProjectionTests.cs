using System.Text.Json;
using AzureFinOps.Dashboard.Endpoints;
using AzureFinOps.Dashboard.AI.Runtime;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;

namespace Dashboard.Tests;

public sealed class TranscriptProjectionTests
{
    [Fact]
    public void ReportCardsReplayInCompletionOrderAndExpireIndividually()
    {
        var store = ArtifactStore.Default;
        var first = store.Register(101, "a.html", "text/html", [1]);
        var second = store.Register(101, "b.html", "text/html", [2]);
        var third = store.Register(101, "c.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [3]);
        try
        {
            store.Remove(second.Id, 101);
            ToolCompleteEvent Ready(ArtifactStore.Entry entry) =>
                new(entry.Id, true, $"__HTML_READY__:{entry.Id}:{entry.FileName}:1 row", null);
            using var result = Project(new UserMessageEvent("Three files"), Ready(first), Ready(second), Ready(first), Ready(third),
                new UserMessageEvent("Next"), new AssistantMessageEvent("answer", "Done"));
            var files = result.RootElement[1].GetProperty("artifacts").EnumerateArray().ToArray();
            Assert.Equal([first.Id, second.Id, third.Id], files.Select(file => file.GetProperty("fileId").GetString()));
            Assert.Equal([false, true, false], files.Select(file => file.GetProperty("expired").GetBoolean()));
            Assert.Empty(result.RootElement[3].GetProperty("artifacts").EnumerateArray());
        }
        finally
        {
            foreach (var entry in new[] { first, second, third }) store.Remove(entry.Id, 101);
        }
    }

    [Fact]
    public void ReplayReconstructsCoverageFromLegacyResultsWithoutCountingKnownAbsencesAsFailures()
    {
        const string batch = "PARTIAL RESULT: 2 of 3 requests failed; a failed request is unknown, not empty. 1 of them is a 404 that says the requested item does not exist, which shows it is absent.\n";
        using var result = Project(new UserMessageEvent("Scope check"), new ToolStartEvent("a", "QueryAzure", "{}"),
            new ToolCompleteEvent("a", true, batch, null));
        var coverage = result.RootElement[1].GetProperty("toolCalls")[0].GetProperty("coverage");
        Assert.Equal("partial", coverage.GetProperty("State").GetString());
        Assert.Equal(1, coverage.GetProperty("Unavailable").GetInt32());
        Assert.Equal(3, coverage.GetProperty("Total").GetInt32());
        Assert.Equal("absent", EvidenceInspector.Classify("QueryAzure", true, batch.Replace("2 of 3", "1 of 3")).State);
        Assert.Equal("pending", EvidenceInspector.Classify("ApplyAzureChange", true, "HTTP 202 Accepted\n{}").State);
        Assert.Equal("recovered", EvidenceInspector.Classify("QueryAzure", true, "HTTP 200 OK\n{}", true).State);
    }

    [Fact]
    public void SessionFailureRetainsItsReasonAfterPartialAnswers()
    {
        var question = new UserMessageEvent("Synthetic spending question");
        var answer = new AssistantMessageEvent("answer", "| Service | Cost |\n|---|---|\n| Compute | USD 25 |");
        var followUp = new AssistantMessageEvent("follow-up", "Synthetic follow-up");
        var error = new TurnErrorEvent("Authentication failed with provider (HTTP 401)", "model_error");

        using var result = Project(question, answer, followUp, error);
        var messages = result.RootElement;
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Contains("USD 25", messages[1].GetProperty("content").GetString());
        Assert.Contains("Synthetic follow-up", messages[1].GetProperty("content").GetString());
        Assert.Equal("system", messages[2].GetProperty("role").GetString());
        Assert.Equal("error", messages[2].GetProperty("terminalStatus").GetString());
        Assert.Contains("HTTP 401", messages[2].GetProperty("content").GetString());
    }

    [Fact]
    public void FailuresBeforeAVisibleUserTurnAreNotConversationReplies()
    {
        var context = new UserMessageEvent("<skill-context>synthetic context</skill-context>");
        var error = new TurnErrorEvent("Synthetic warmup failure", "model_error");
        using var result = Project(context, error);
        Assert.Equal(0, result.RootElement.GetArrayLength());
    }

    [Fact]
    public void FailureDoesNotBecomeTheNextTurnsAnswer()
    {
        var first = new UserMessageEvent("First question");
        var error = new TurnErrorEvent("Synthetic failure", "model_error");
        var second = new UserMessageEvent("Second question");
        var answer = new AssistantMessageEvent("answer", "Second answer");
        using var result = Project(first, error, second, answer);
        Assert.Equal(4, result.RootElement.GetArrayLength());
        Assert.Equal("error", result.RootElement[1].GetProperty("terminalStatus").GetString());
        Assert.Equal("Second question", result.RootElement[2].GetProperty("content").GetString());
        Assert.Equal("Second answer", result.RootElement[3].GetProperty("content").GetString());
    }

    [Fact]
    public void ToolsReplayWithTheirResultsAndCharts()
    {
        var question = new UserMessageEvent("Synthetic chart question");
        var start = new ToolStartEvent("call-1", "RenderChart", "{\"type\":\"bar\"}");
        var done = new ToolCompleteEvent("call-1", true, "{\"type\":\"bar\",\"data\":[]}", null);
        var pending = new ToolStartEvent("call-2", "QueryAzure", "{}");
        var answer = new AssistantMessageEvent("answer", "Synthetic answer");
        using var result = Project(question, start, done, pending, answer);
        var reply = result.RootElement[1];
        Assert.Equal("Synthetic answer", reply.GetProperty("content").GetString());
        var tools = reply.GetProperty("toolCalls");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.True(tools[0].GetProperty("success").GetBoolean());
        Assert.Equal(JsonValueKind.Null, tools[1].GetProperty("success").ValueKind);
        Assert.Equal(JsonValueKind.Null, tools[1].GetProperty("durationMs").ValueKind);
        Assert.Equal(1, reply.GetProperty("charts").GetArrayLength());
    }

    [Fact]
    public void ToolsReplayWithTheirDurations()
    {
        var started = DateTimeOffset.Parse("2026-10-03T06:00:00Z");
        var question = new UserMessageEvent("Synthetic pricing question");
        var measuredStart = new ToolStartEvent("call-1", "QueryAzure", "{}") { Timestamp = started };
        var measured = new ToolCompleteEvent("call-1", true, "{}", null, 1234) { Timestamp = started.AddSeconds(9) };
        var searchStart = new ToolStartEvent("call-2", "web_search", null) { Timestamp = started };
        var search = new ToolCompleteEvent("call-2", true, "{}", null) { Timestamp = started.AddMilliseconds(2600) };
        var answer = new AssistantMessageEvent("answer", "Synthetic answer");
        using var result = Project(question, measuredStart, searchStart, measured, search, answer);
        var tools = result.RootElement[1].GetProperty("toolCalls");
        Assert.Equal(1234, tools[0].GetProperty("durationMs").GetInt64());
        Assert.Equal(2600, tools[1].GetProperty("durationMs").GetInt64());
    }

    [Fact]
    public void PersistedThinkingReplaysWithItsAnswer()
    {
        var question = new UserMessageEvent("Synthetic question");
        var firstThought = new ReasoningEvent("**Checking scope**\n\nReading the subscription list.");
        var start = new ToolStartEvent("call-1", "QueryAzure", "{}");
        var done = new ToolCompleteEvent("call-1", true, "{}", null);
        var secondThought = new ReasoningEvent("**Summarizing**\n\nTotals are ready.");
        var answer = new AssistantMessageEvent("answer", "Synthetic answer");
        var next = new UserMessageEvent("Next question");
        var plain = new AssistantMessageEvent("plain", "Plain answer");
        using var result = Project(question, firstThought, start, done, secondThought, answer, next, plain);
        var reply = result.RootElement[1];
        Assert.Equal("**Checking scope**\n\nReading the subscription list.\n\n**Summarizing**\n\nTotals are ready.",
            reply.GetProperty("thinking").GetString());
        Assert.Equal("Synthetic answer", reply.GetProperty("content").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement[3].GetProperty("thinking").ValueKind);
    }

    [Fact]
    public void ThinkingAloneDoesNotBecomeAnAnswer()
    {
        var question = new UserMessageEvent("Synthetic question");
        var thought = new ReasoningEvent("**Planning**");
        var error = new TurnErrorEvent("Synthetic failure", "model_error");
        using var result = Project(question, thought, error);
        Assert.Equal(2, result.RootElement.GetArrayLength());
        Assert.Equal("system", result.RootElement[1].GetProperty("role").GetString());
    }

    [Fact]
    public void ARatingFollowsTheAnswerToItsQuestionAndTheLatestOneWins()
    {
        var context = new UserMessageEvent("<skill-context>synthetic context</skill-context>");
        var first = new UserMessageEvent("[CONTEXT: synthetic] First question");
        var firstAnswer = new AssistantMessageEvent("a1", "First answer");
        var second = new UserMessageEvent("Second question");
        var secondAnswer = new AssistantMessageEvent("a2", "Second answer");
        AgentEvent[] events =
        [
            context, first, firstAnswer, second, secondAnswer,
            new AnswerFeedbackEvent(2, "down"), new AnswerFeedbackEvent(1, "up"),
            new AnswerFeedbackEvent(2, "none"), new AnswerFeedbackEvent(1, "down"),
        ];

        using var result = Project(events);
        Assert.Equal("down", result.RootElement[1].GetProperty("feedback").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement[3].GetProperty("feedback").ValueKind);
        Assert.Equal(new[] { 1, 2 }, SessionEndpoints.AnsweredTurns(events).Order());
        Assert.Equal(new Dictionary<int, string> { [1] = "down" }, SessionEndpoints.AnswerFeedback(events));
    }

    [Fact]
    public void AQuestionWithoutAnAnswerCannotBeRated()
    {
        AgentEvent[] events =
        [
            new UserMessageEvent("Answered question"), new AssistantMessageEvent("a1", "Answer"),
            new UserMessageEvent("Failed question"), new TurnErrorEvent("Synthetic failure", "model_error"),
        ];
        Assert.Equal(new[] { 1 }, SessionEndpoints.AnsweredTurns(events).Order());
    }

    [Fact]
    public void AFeedbackEventRoundTripsThroughTheTranscriptFormat()
    {
        var json = JsonSerializer.Serialize<AgentEvent>(new AnswerFeedbackEvent(3, "up"));
        Assert.Contains("\"type\":\"feedback\"", json);
        var parsed = Assert.IsType<AnswerFeedbackEvent>(JsonSerializer.Deserialize<AgentEvent>(json));
        Assert.Equal((3, "up"), (parsed.Turn, parsed.Rating));
    }

    // Reopened conversations lost the consent button their answer told the user to press.
    [Fact]
    public void AReopenedConversationOffersTheConsentButtonsItsResultsAskedFor()
    {
        var missing = AzureFinOps.Dashboard.Infrastructure.HttpHelper.TokenMissing("LogAnalyticsToken", null, "test");
        AgentEvent[] events =
        [
            new UserMessageEvent("Which machines send Syslog?"),
            new ToolStartEvent("call-1", "QueryAzure", "{}"),
            new ToolCompleteEvent("call-1", false, missing, null),
            new AssistantMessageEvent("answer", "Press Grant Log Analytics access."),
            new UserMessageEvent("And again?"),
            new ToolStartEvent("call-2", "QueryAzure", "{}"),
            new ToolCompleteEvent("call-2", false, missing, null),
            new ToolStartEvent("call-3", "QueryAzure", "{}"),
            new ToolCompleteEvent("call-3", true, "HTTP 200 OK\n{}", null),
        ];

        var action = Assert.Single(SessionEndpoints.ConsentActions(events));
        Assert.Equal("""{"label":"Grant Log Analytics access","href":"/auth/microsoft?tier=loganalytics"}""", JsonSerializer.Serialize(action));
        Assert.Empty(SessionEndpoints.ConsentActions([new UserMessageEvent("hi"), new AssistantMessageEvent("a", "hello")]));
    }

    private static JsonDocument Project(params AgentEvent[] events) =>
        JsonDocument.Parse(JsonSerializer.Serialize(SessionEndpoints.BuildTranscript(events, 101)));
}
