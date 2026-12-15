using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AzureFinOps.Dashboard.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AzureFinOps.Dashboard.Infrastructure;

internal sealed class CostQueryCoordinator(TimeProvider? timeProvider = null) : IDisposable
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, TenantState> _tenants = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 8 * 1024 * 1024 });
    private static readonly TimeSpan FreshLifetime = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan MaximumAutomaticWait = TimeSpan.FromMinutes(5);

    private sealed class TenantState
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal readonly object Sync = new();
        internal DateTimeOffset RetryAtUtc;
    }

    private sealed record CachedResponse(string Response, DateTimeOffset RetrievedUtc);

    internal async Task<string> ExecuteAsync(string tenantKey, string requestKey,
        Func<CancellationToken, Task<string>> send, CancellationToken cancellationToken,
        Func<DateTimeOffset, bool, Task>? reportCooldown = null)
    {
        var tenant = _tenants.GetOrAdd(tenantKey, _ => new TenantState());
        var queued = Stopwatch.GetTimestamp();
        await tenant.Gate.WaitAsync(cancellationToken);
        try
        {
            Activity.Current?.SetTag("cost.queue_ms", Stopwatch.GetElapsedTime(queued).TotalMilliseconds);
            var now = _clock.GetUtcNow();
            DateTimeOffset retryAt;
            lock (tenant.Sync) retryAt = tenant.RetryAtUtc;
            var turn = CurrentTurn();
            var blocked = retryAt > now || turn?.CostQueriesBlocked == true;
            if (_cache.TryGetValue<CachedResponse>(requestKey, out var cached) && cached is not null
                && (blocked || now - cached.RetrievedUtc <= FreshLifetime))
            {
                if (blocked && reportCooldown is not null) await reportCooldown(retryAt, false);
                return Annotate(cached.Response, blocked ? "stale_during_cooldown" : "cached", cached.RetrievedUtc, retryAt);
            }
            var latestWaitEnd = now + MaximumAutomaticWait;
            while (blocked)
            {
                var remaining = retryAt - _clock.GetUtcNow();
                if (turn?.CostQueriesBlocked != true && remaining <= TimeSpan.Zero) break;
                var willWait = turn?.CostQueriesBlocked != true && reportCooldown is not null
                    && remaining > TimeSpan.Zero && retryAt <= latestWaitEnd;
                if (reportCooldown is not null) await reportCooldown(retryAt, willWait);
                if (willWait)
                {
                    await Task.Delay(remaining, _clock, cancellationToken);
                    now = _clock.GetUtcNow();
                    lock (tenant.Sync) retryAt = tenant.RetryAtUtc;
                    blocked = retryAt > now || turn?.CostQueriesBlocked == true;
                    continue;
                }
                return "HTTP 429 TooManyRequests\n" + JsonSerializer.Serialize(new
                {
                    error = new { code = "CostManagementCooldown", message = "Cost Management is cooling down. No request was sent. Do not query this service again in this turn." },
                    retryAtUtc = retryAt,
                    blockedForTurn = turn?.CostQueriesBlocked == true
                });
            }

            var response = await send(cancellationToken);
            now = _clock.GetUtcNow();
            if (response.StartsWith("HTTP 200 ", StringComparison.Ordinal))
            {
                if (response.Length <= 262144)
                    _cache.Set(requestKey, new CachedResponse(response, now), new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1),
                        Size = response.Length * 2L + requestKey.Length * 2L
                    });
                return Annotate(response, "queried", now, default);
            }
            lock (tenant.Sync) retryAt = tenant.RetryAtUtc;
            return Annotate(response, "not_available", now, retryAt);
        }
        finally { tenant.Gate.Release(); }
    }

    internal DateTimeOffset RecordThrottle(string tenantKey, double seconds, bool final = true)
    {
        var tenant = _tenants.GetOrAdd(tenantKey, _ => new TenantState());
        var now = _clock.GetUtcNow();
        var safeSeconds = double.IsFinite(seconds) && seconds > 0 ? seconds : 60;
        var deadline = safeSeconds >= (DateTimeOffset.MaxValue - now).TotalSeconds
            ? DateTimeOffset.MaxValue : now.AddSeconds(safeSeconds);
        lock (tenant.Sync)
        {
            if (deadline > tenant.RetryAtUtc) tenant.RetryAtUtc = deadline;
            deadline = tenant.RetryAtUtc;
        }
        var turn = CurrentTurn();
        if (final) turn?.BlockCostQueries();
        if (turn is not null) turn.NextEligibleCostQueryUtc = deadline;
        return deadline;
    }

    private static TurnExecution? CurrentTurn() =>
        ToolExecutionContext.Current?.SessionId is { } sessionId && TurnExecution.Active.TryGetValue(sessionId, out var turn) ? turn : null;

    internal static string TenantKey(string token)
    {
        try
        {
            var jwt = new JsonWebToken(token);
            if (jwt.TryGetClaim("tid", out var tenant)) return Digest("tenant:" + tenant.Value);
        }
        catch (ArgumentException) { }
        return Digest("credential:" + token);
    }

    internal static string RequestKey(string token, string method, string url, string? body)
    {
        var normalized = body ?? "";
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var document = JsonDocument.Parse(body);
                using var buffer = new MemoryStream();
                using (var writer = new Utf8JsonWriter(buffer)) WriteCanonical(writer, document.RootElement);
                normalized = Encoding.UTF8.GetString(buffer.ToArray());
            }
            catch (JsonException) { }
        }
        return Digest(token + "\n" + method + "\n" + url + "\n" + normalized);
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            writer.WriteStartObject();
            foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
            {
                writer.WritePropertyName(property.Name);
                WriteCanonical(writer, property.Value);
            }
            writer.WriteEndObject();
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray()) WriteCanonical(writer, item);
            writer.WriteEndArray();
        }
        else value.WriteTo(writer);
    }

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private const string BillingFreshness = "Billing data may be delayed; retrieval time is not the billing data timestamp.";

    private static string Annotate(string response, string cacheStatus, DateTimeOffset retrievedUtc, DateTimeOffset retryAt) =>
        WithCacheStatus(response, cacheStatus, retrievedUtc, retryAt, BillingFreshness) ?? response;

    /// <summary>Adds the root _finops record (cache status, retrieval time, freshness) to a JSON response, or returns null
    /// when the body is not a JSON object and so cannot carry it.</summary>
    internal static string? WithCacheStatus(string response, string cacheStatus, DateTimeOffset retrievedUtc, DateTimeOffset retryAt, string freshness)
    {
        var separator = response.IndexOf('\n');
        if (separator < 0) return null;
        var bodyStart = separator + 1;
        if (response.AsSpan(bodyStart).StartsWith("Current UTC time: ", StringComparison.Ordinal))
        {
            var timestampEnd = response.IndexOf('\n', bodyStart);
            if (timestampEnd < 0) return null;
            bodyStart = timestampEnd + 1;
        }
        try
        {
            if (JsonNode.Parse(response[bodyStart..]) is not JsonObject body) return null;
            body["_finops"] = JsonSerializer.SerializeToNode(new
            {
                cacheStatus,
                retrievedAtUtc = retrievedUtc,
                dataAsOfUtc = (DateTimeOffset?)null,
                freshness,
                retryAtUtc = retryAt == default ? (DateTimeOffset?)null : retryAt
            });
            return response[..bodyStart] + body.ToJsonString();
        }
        catch (JsonException) { return null; }
    }

    public void Dispose()
    {
        _cache.Dispose();
        foreach (var state in _tenants.Values) state.Gate.Dispose();
    }
}