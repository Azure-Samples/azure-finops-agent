using System.Collections.Concurrent;
using AzureFinOps.Dashboard.AI;
using Microsoft.Extensions.Caching.Memory;

namespace AzureFinOps.Dashboard.Infrastructure;

internal sealed record CachedRead(string Response, DateTimeOffset RetrievedUtc);

internal sealed class ToolExecutionContext : IDisposable
{
    private static readonly AsyncLocal<ToolExecutionContext?> Ambient = new();
    private readonly ToolExecutionContext? _previous;
    internal static ToolExecutionContext? Current => Ambient.Value;
    internal string? SessionId { get; }
    internal long? UserId { get; }
    internal CancellationToken CancellationToken { get; }

    /// <summary>
    /// Measured execution time of each function call by call ID. Parallel results reach the stream together once the
    /// whole batch finishes, so the stream alone would show every call as long as the slowest one.
    /// </summary>
    internal ConcurrentDictionary<string, long> ToolDurations { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, byte> RetriedCalls { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, byte> ReportedLevels { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, byte> IssuedReports { get; } = new(StringComparer.Ordinal);
    internal ConcurrentDictionary<string, byte> ReportSchemas { get; } = new(StringComparer.Ordinal);

    internal TurnExecution? Turn => SessionId is not null && TurnExecution.Active.TryGetValue(SessionId, out var turn)
        && turn.UserId == UserId ? turn : null;

    // The projection is not part of the source request. Keep its input only in this turn, not in long-lived user tools.
    private const int ReadBudget = 4 * 1024 * 1024;
    private readonly Lazy<MemoryCache> _reads = new(() => new(new MemoryCacheOptions { SizeLimit = ReadBudget }));
    internal ConcurrentDictionary<string, SemaphoreSlim> PriceReads { get; } = new(StringComparer.Ordinal);
    internal bool Interactive => UserId.HasValue && !string.IsNullOrEmpty(SessionId) &&
        !CancellationToken.IsCancellationRequested && Turn?.IsScheduled != true;
    internal T? Find<T>(string key) where T : class =>
        _reads.IsValueCreated && Interactive ? _reads.Value.Get<T>(key) : null;
    internal CachedRead? FindRead(string key) => Find<CachedRead>(key);

    internal void RememberRead(string key, string response, DateTimeOffset retrievedUtc) =>
        Remember(key, new CachedRead(response, retrievedUtc), response.Length);

    internal bool Remember<T>(string key, T value, int characters, bool forReport = false) where T : class
    {
        var size = (characters + (long)key.Length) * 2;
        if (size > ReadBudget || !Interactive) return false;
        _reads.Value.Set(key, value, new MemoryCacheEntryOptions
        {
            Size = size,
            // Already-projected rows may be needed at the end of a long assessment. They cannot answer another query.
            AbsoluteExpirationRelativeToNow = forReport ? null : CostQueryCoordinator.FreshLifetime
        });
        return _reads.Value.TryGetValue(key, out _);
    }

    internal static void MarkRetry()
    {
        if (Microsoft.Extensions.AI.FunctionInvokingChatClient.CurrentContext?.CallContent.CallId is { } id)
            Current?.RetriedCalls.TryAdd(id, 0);
    }

    internal ToolExecutionContext(string? sessionId, long? userId, CancellationToken cancellationToken)
    {
        _previous = Ambient.Value;
        SessionId = sessionId;
        UserId = userId;
        CancellationToken = cancellationToken;
        Ambient.Value = this;
    }

    public void Dispose()
    {
        Ambient.Value = _previous;
        if (_reads.IsValueCreated) _reads.Value.Dispose();
        foreach (var gate in PriceReads.Values) gate.Dispose();
    }
}