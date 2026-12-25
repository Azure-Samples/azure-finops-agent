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

    internal TurnExecution? Turn => SessionId is not null && TurnExecution.Active.TryGetValue(SessionId, out var turn)
        && turn.UserId == UserId ? turn : null;

    // The projection is not part of the source request. Keep its input only in this turn, not in long-lived user tools.
    private const int ReadBudget = 4 * 1024 * 1024;
    private readonly Lazy<MemoryCache> _reads = new(() => new(new MemoryCacheOptions { SizeLimit = ReadBudget }));
    internal ConcurrentDictionary<string, SemaphoreSlim> PriceReads { get; } = new(StringComparer.Ordinal);
    internal CachedRead? FindRead(string key) =>
        _reads.IsValueCreated && Turn?.IsScheduled != true ? _reads.Value.Get<CachedRead>(key) : null;

    internal void RememberRead(string key, string response, DateTimeOffset retrievedUtc)
    {
        var size = (response.Length + key.Length) * 2L;
        if (size > ReadBudget || CancellationToken.IsCancellationRequested || Turn?.IsScheduled == true) return;
        _reads.Value.Set(key, new CachedRead(response, retrievedUtc), new MemoryCacheEntryOptions
        {
            Size = size,
            AbsoluteExpirationRelativeToNow = CostQueryCoordinator.FreshLifetime
        });
    }

    // Query results a report of this turn takes its rows from; like the source reads above they end with the turn.
    private const int KeptCharacterBudget = 4 * 1024 * 1024;
    private int _keptCharacters;
    internal ConcurrentDictionary<string, KeptRows> KeptRows { get; } = new(StringComparer.Ordinal);
    internal bool ReserveKeptCharacters(int characters)
    {
        if (Interlocked.Add(ref _keptCharacters, characters) <= KeptCharacterBudget) return true;
        Interlocked.Add(ref _keptCharacters, -characters);
        return false;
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