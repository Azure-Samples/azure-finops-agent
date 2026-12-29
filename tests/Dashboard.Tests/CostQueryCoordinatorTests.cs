using System.Net;
using System.Text.Json;
using AzureFinOps.Dashboard.AI;
using AzureFinOps.Dashboard.AI.Tools;
using AzureFinOps.Dashboard.Infrastructure;

namespace Dashboard.Tests;

public sealed class CostQueryCoordinatorTests
{
    private const string Result = "HTTP 200 OK\n{\"properties\":{\"rows\":[[42.73,\"USD\"]]}}";

    [Theory]
    [InlineData("""[[25,"Credit","VM"]]""", true)]
    [InlineData("""[[45,"OnDemand","VM"],[12,"Credit","VM"]]""", true)]
    [InlineData("""[[8,"Reservation","VM"],[9,"SavingsPlan","VM"],[2,"OnDemand","Credit"]]""", false)]
    [InlineData("[]", false)]
    public async Task CreditPricingSurvivesAProjectionWithoutChangingSourceCoverage(string rows, bool credit)
    {
        using var coordinator = new CostQueryCoordinator();
        var response = $$$"""
            HTTP 200 OK
            {"properties":{"columns":[{"name":"PreTaxCost"},{"name":"PricingModel"},{"name":"Meter"}],"rows":{{{rows}}}}}
            """;
        var calls = 0;
        Task<string> Send(CancellationToken _) { calls++; return Task.FromResult(response); }
        foreach (var expected in new[] { "queried", "cached" })
        {
            var read = await coordinator.ExecuteAsync("tenant", "cost", Send, default);
            var result = AzureQueryTools.Crop(read, "properties.rows.Count()", null, default);
            Assert.Contains($"\"cacheStatus\":\"{expected}\"", result);
            Assert.Equal(credit, result.Contains("PricingModel=Credit", StringComparison.Ordinal));
            Assert.False(EvidenceInspector.Inspect(result).Partial);
        }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SameTenantSerializesWithoutBlockingAnotherTenant()
    {
        using var coordinator = new CostQueryCoordinator();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = coordinator.ExecuteAsync("tenant-a", "request-a", async token => { entered.SetResult(); await release.Task.WaitAsync(token); return Result; }, default);
        await entered.Task;
        var second = coordinator.ExecuteAsync("tenant-a", "request-b", token => { secondEntered.SetResult(); return Task.FromResult(Result); }, default);
        try
        {
            Assert.False(secondEntered.Task.IsCompleted);
            await coordinator.ExecuteAsync("tenant-b", "request-c", token => Task.FromResult(Result), default).WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, second);
        Assert.True(secondEntered.Task.IsCompleted);
    }

    [Fact]
    public async Task IdenticalQueriesShareCachedResultButCredentialsDoNot()
    {
        using var coordinator = new CostQueryCoordinator();
        var calls = 0;
        Task<string> Send(CancellationToken token) { Interlocked.Increment(ref calls); return Task.FromResult(Result); }
        var firstKey = CostQueryCoordinator.RequestKey("owner-a", "POST", "https://example.test/query", "{\"a\":1,\"b\":2}");
        var secondKey = CostQueryCoordinator.RequestKey("owner-a", "POST", "https://example.test/query", "{ \"b\":2, \"a\":1 }");
        Assert.Equal(firstKey, secondKey);
        await coordinator.ExecuteAsync("tenant", firstKey, Send, default);
        var cached = await coordinator.ExecuteAsync("tenant", secondKey, Send, default);
        Assert.Equal(1, calls);
        Assert.Contains("\"cacheStatus\":\"cached\"", cached);
        var otherKey = CostQueryCoordinator.RequestKey("owner-b", "POST", "https://example.test/query", "{\"a\":1,\"b\":2}");
        await coordinator.ExecuteAsync("tenant", otherKey, Send, default);
        Assert.Equal(2, calls);
        await coordinator.ExecuteAsync("tenant", firstKey, Send, default, cacheable: false);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task CorrectingAProjectionOfALargeCostTableDoesNotSendThePostAgain()
    {
        using var coordinator = new CostQueryCoordinator();
        var sends = 0;
        var response = "HTTP 200 OK\nCurrent UTC time: 2026-01-01 00:00:00\nETag: \"v1\"\n" +
            $$$"""{"properties":{"columns":[{"name":"PreTaxCost"}],"rows":[[12],[3]]},"padding":"{{{new string('x', 300_000)}}}"}""";
        Task<string> Send(CancellationToken _) { sends++; return Task.FromResult(response); }
        Task<string> Read(string key) => coordinator.ExecuteAsync("tenant", key, Send, default);
        using (var context = new ToolExecutionContext("chat", 101, default))
        {
            var failed = AzureQueryTools.Crop(await Read("same"), "properties.rows.Sum(r => r.total)", null, default);
            Assert.StartsWith("Error: the query failed", failed);
            var corrected = AzureQueryTools.Crop(await Read("same"), "properties.rows.Sum(r => r.PreTaxCost)", null, default);
            Assert.EndsWith("Query result:\n15", corrected);
            Assert.Equal(1, sends);
            Assert.Contains("ETag: \"v1\"", corrected);
            Assert.Contains("\"cacheStatus\":\"cached\"", corrected);
            Assert.False(EvidenceInspector.Inspect(corrected).Fresh);
            await Read("different-request-or-credential");
            Assert.Equal(2, sends);
        }
        using var next = new ToolExecutionContext("chat", 101, default);
        await Read("same");
        Assert.Equal(3, sends);
    }

    [Fact]
    public async Task AResponseWithHeadersCannotLoseItsCacheLabelInABatch()
    {
        using var coordinator = new CostQueryCoordinator();
        var calls = 0;
        Task<string> Send(CancellationToken _)
        {
            calls++;
            return Task.FromResult("HTTP 200 OK\nETag: \"v1\"\n{\"properties\":{\"rows\":[[7]]}}");
        }
        await coordinator.ExecuteAsync("tenant", "request", Send, default);
        var result = await AzureQueryTools.FanOutAsync(["/a", "/b"], "POST", null, null,
            (_, token) => coordinator.ExecuteAsync("tenant", "request", Send, token), default);
        Assert.Equal(1, calls);
        Assert.Contains("\"cacheStatus\":\"cached\"", result);
        Assert.False(EvidenceInspector.Inspect(result).Fresh);
    }

    [Fact]
    public async Task ScheduledRunsNeitherReuseNorPopulateTheInteractiveBillingCache()
    {
        using var coordinator = new CostQueryCoordinator();
        var sends = 0;
        Task<string> Send(CancellationToken _) { sends++; return Task.FromResult(Result); }
        await coordinator.ExecuteAsync("tenant", "request", Send, default);
        Assert.True(TurnExecution.TryBegin(Guid.NewGuid().ToString(), 101, null, out var turn));
        try
        {
            turn.IsScheduled = true;
            using var context = new ToolExecutionContext(turn.SessionId, 101, default);
            var read = await coordinator.ExecuteAsync("tenant", "request", Send, default);
            Assert.Equal(2, sends);
            Assert.Contains("\"cacheStatus\":\"queried\"", read);
            await coordinator.ExecuteAsync("tenant", "scheduled-only", Send, default);
            CopilotReportCache.Store(turn.SessionId, Result, DateTimeOffset.UtcNow);
        }
        finally { turn.ConfirmTerminal(); await turn.FinishAsync(); }
        Assert.Null(CopilotReportCache.TryGet(turn.SessionId));
        var interactive = await coordinator.ExecuteAsync("tenant", "scheduled-only", Send, default);
        Assert.Contains("\"cacheStatus\":\"queried\"", interactive);
        Assert.Equal(4, sends);
    }

    [Fact]
    public async Task FullCooldownSurvivesNewRequestsAndLabelsStaleData()
    {
        var clock = new TestClock();
        using var coordinator = new CostQueryCoordinator(clock);
        var calls = 0;
        Task<string> Send(CancellationToken token) { calls++; return Task.FromResult(Result); }
        await coordinator.ExecuteAsync("tenant", "known", Send, default);
        coordinator.RecordThrottle("tenant", 300);
        var stale = await coordinator.ExecuteAsync("tenant", "known", Send, default);
        Assert.Contains("stale_during_cooldown", stale);
        Assert.Contains("HTTP 429", await coordinator.ExecuteAsync("tenant", "unknown", Send, default));
        clock.Advance(TimeSpan.FromSeconds(299));
        Assert.Contains("HTTP 429", await coordinator.ExecuteAsync("tenant", "unknown", Send, default));
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        var fresh = await coordinator.ExecuteAsync("tenant", "unknown", Send, default);
        Assert.Equal(2, calls);
        using var parsed = JsonDocument.Parse(fresh[(fresh.IndexOf('\n') + 1)..]);
        Assert.Equal(42.73m, parsed.RootElement.GetProperty("properties").GetProperty("rows")[0][0].GetDecimal());
        Assert.Equal(JsonValueKind.Null, parsed.RootElement.GetProperty("_finops").GetProperty("dataAsOfUtc").ValueKind);
    }

    [Fact]
    public void ServiceRetryDeadlineIsNotShortened()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-qpu-retry-after", "300");
        Assert.Equal(300, HttpHelper.ResolveRetryAfterSeconds(response, 0));
    }

    [Fact]
    public void LongestCostThrottleHeaderWinsAndMissingHeadersUseOneMinute()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        Assert.Equal(60, HttpHelper.ResolveRetryAfterSeconds(response, 0, costQuery: true));
        response.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-qpu-retry-after", "10");
        response.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-clienttype-retry-after", "300");
        response.Headers.Add("x-ms-ratelimit-microsoft.costmanagement-entity-retry-after", "120");
        response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(600));
        Assert.Equal(600, HttpHelper.ResolveRetryAfterSeconds(response, 0, costQuery: true));
        response.Headers.Add("x-ms-ratelimit-microsoft.consumption-retry-after", "1200");
        Assert.Equal(1200, HttpHelper.ResolveRetryAfterSeconds(response, 0, costQuery: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimestampedResponsesPreserveCostEvidenceAndRetryDeadline(bool throttled)
    {
        var clock = new TestClock();
        using var coordinator = new CostQueryCoordinator(clock);
        const string timestamp = "Current UTC time: 2026-01-01 00:00:00\n";
        var result = await coordinator.ExecuteAsync("tenant", "request", token =>
        {
            if (throttled) coordinator.RecordThrottle("tenant", 300);
            return Task.FromResult(throttled
                ? "HTTP 429 TooManyRequests\n" + timestamp + "{\"error\":{\"code\":\"429\",\"message\":\"Please retry.\"}}"
                : "HTTP 200 OK\n" + timestamp + "{\"properties\":{\"rows\":[[42.73,\"USD\"]]}}");
        }, default);
        Assert.Contains(timestamp, result);
        var bodyStart = result.IndexOf(timestamp, StringComparison.Ordinal) + timestamp.Length;
        using var parsed = JsonDocument.Parse(result[bodyStart..]);
        var evidence = parsed.RootElement.GetProperty("_finops");
        Assert.Equal(throttled ? "not_available" : "queried", evidence.GetProperty("cacheStatus").GetString());
        if (throttled)
            Assert.Equal(clock.GetUtcNow().AddMinutes(5), evidence.GetProperty("retryAtUtc").GetDateTimeOffset());
        else
            Assert.Equal(JsonValueKind.Null, evidence.GetProperty("retryAtUtc").ValueKind);
    }

    [Fact]
    public async Task CancellingCooldownWaitReleasesTenantGateWithoutDispatch()
    {
        var clock = new TestClock();
        using var coordinator = new CostQueryCoordinator(clock);
        using var cancellation = new CancellationTokenSource();
        coordinator.RecordThrottle("tenant", 60);
        var calls = 0;
        Task<string> Send(CancellationToken token) { calls++; return Task.FromResult(Result); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.ExecuteAsync("tenant", "request", Send, cancellation.Token,
            (deadline, willRetry) =>
            {
                Assert.True(willRetry);
                cancellation.Cancel();
                return Task.CompletedTask;
            }));
        Assert.Equal(0, calls);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.StartsWith("HTTP 200", await coordinator.ExecuteAsync("tenant", "request", Send, default).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OnlyFinalThrottleBlocksTheTurnAndItStaysBlockedAfterDeadline()
    {
        var clock = new TestClock();
        using var coordinator = new CostQueryCoordinator(clock);
        var sessionId = Guid.NewGuid().ToString();
        Assert.True(TurnExecution.TryBegin(sessionId, 101, null, out var turn));
        try
        {
            using var context = new ToolExecutionContext(sessionId, 101, CancellationToken.None);
            coordinator.RecordThrottle("tenant", 1, final: false);
            Assert.False(turn.CostQueriesBlocked);
            coordinator.RecordThrottle("tenant", 60);
            Assert.True(turn.CostQueriesBlocked);
            clock.Advance(TimeSpan.FromSeconds(60));
            var calls = 0;
            var response = await coordinator.ExecuteAsync("tenant", "new-request", token => { calls++; return Task.FromResult(Result); }, default,
                (deadline, willRetry) => { Assert.False(willRetry); return Task.CompletedTask; });
            Assert.Contains("\"blockedForTurn\":true", response);
            Assert.Equal(0, calls);
        }
        finally
        {
            turn.ConfirmTerminal();
            await turn.FinishAsync();
        }
    }
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(TimeSpan duration) => _now += duration;
    }
}