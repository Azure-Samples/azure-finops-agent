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
    internal const string TooLargeToKeep = "the result is too large for one report; select fewer fields or aggregate";
    private readonly Lock _keeping = new();
    private readonly Dictionary<string, KeptResult> _kept = new(StringComparer.Ordinal);

    /// <summary>Every kept list by the name a report sheet gives as rowsFrom.</summary>
    internal Dictionary<string, KeptRows> KeptRows
    {
        get { lock (_keeping) return _kept.Values.SelectMany(result => result.Lists).ToDictionary(StringComparer.Ordinal); }
    }

    /// <summary>
    /// Drops what an earlier model response kept under the name when a new call takes it, so that a call which then fails,
    /// or whose rows cannot be kept, never leaves older rows for a report. A parallel call of the same response keeps its
    /// rows, also when it finished (from a cache) before this one began.
    /// </summary>
    internal void ReleaseKept(string name, int? round)
    {
        lock (_keeping)
            if (_kept.TryGetValue(name, out var kept) && (kept.Round is null || kept.Round != round)) _kept.Remove(name);
    }

    /// <summary>Keeps one call's result under its name and returns null, or returns why it was not kept.</summary>
    internal string? Keep(string name, KeptResult result)
    {
        lock (_keeping)
        {
            if (_kept.ContainsKey(name)) return $"another call of the same response already kept its rows as {name}; repeat this read with a different keepAs";
            if (_kept.Values.Sum(kept => kept.Characters) + result.Characters > KeptCharacterBudget) return TooLargeToKeep;
            _kept[name] = result;
            return null;
        }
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