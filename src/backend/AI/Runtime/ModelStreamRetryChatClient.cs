using System.ClientModel;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI.Responses;

namespace AzureFinOps.Dashboard.AI.Runtime;

/// <summary>
/// Resends one model request once when its stream fails before it produced answer text, a function call or a hosted
/// web search: the service's <c>server_error</c> ("The model deployment encountered an error processing your request.
/// You can retry your request") or a transient service-unavailable error reported inside the stream, or a stream that
/// died on the wire (the client's read timeout, or a dropped connection). The SDK retries HTTP 5xx and a request that
/// timed out before its response started, but not a stream that already opened, and such a failure otherwise ends
/// the whole turn without an answer after every tool round succeeded. A request that continues a response the
/// service has not made visible yet is resent once too, after <see cref="PreviousResponseRetryDelay"/>, and one the
/// service refuses inside the stream for its rate limit is resent twice, after <see cref="RateLimitDelay"/>. Sits below
/// Agent Framework's function invocation, so only the failed model request is sent again, never a tool.
/// </summary>
internal sealed partial class ModelStreamRetryChatClient(IChatClient inner, ILogger logger, Func<TimeSpan, CancellationToken, Task>? delay = null) : DelegatingChatClient(inner)
{
    /// <summary>Shown when a model stream stops twice in a row, or after the answer had started.</summary>
    internal const string StalledMessage = "The connection to the model stopped responding, so this answer stopped. Ask again.";

    /// <summary>
    /// The Responses API stores a response after its stream ends, and a request continuing it can arrive first: the AI
    /// quality report for fbffa20 (19 November 2026) lost a turn when a calculation returned in 12 ms and the next request
    /// was answered 400 previous_response_not_found, for a response the service then listed as completed and stored.
    /// </summary>
    internal static readonly TimeSpan PreviousResponseRetryDelay = TimeSpan.FromSeconds(2);

    // The SDK waits out an HTTP 429, but a busy deployment can also accept a request and report its limit as the stream's
    // first event. That ended a 50-second answer whose every tool call had succeeded (local run, 26 December 2026).
    private static readonly TimeSpan[] RateLimitWaits = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
    private static readonly TimeSpan LongestRateLimitWait = TimeSpan.FromSeconds(60);

    // A refusal arrives as two events, and either can name the wait. One that names none reads on this long for the other.
    private static readonly TimeSpan RefusalReadLimit = TimeSpan.FromSeconds(1);

    /// <summary>The wait before a rate-limited request is sent again: the longer of the one the service names and 10, then 30, seconds, at most a minute.</summary>
    internal static TimeSpan RateLimitDelay(string? message, int resent)
    {
        var least = RateLimitWaits[resent];
        var named = NamedWait().Match(message ?? "");
        if (!named.Success || !double.TryParse(named.Groups["wait"].ValueSpan, System.Globalization.CultureInfo.InvariantCulture, out var value)) return least;
        var seconds = Math.Min(named.Groups["unit"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase) ? value / 1000 : value, LongestRateLimitWait.TotalSeconds);
        return seconds > least.TotalSeconds ? TimeSpan.FromSeconds(seconds) : least;
    }

    // "Please retry after 12 seconds." and "Please try again in 320ms."
    [GeneratedRegex(@"(?:retry after|try again in)\s+(?<wait>\d+(?:\.\d+)?)\s*(?<unit>ms|milliseconds?|s\b|sec)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedWait();

    /// <summary>
    /// The message of the rate limit an update reports, or null when it reports none. The service sends a
    /// <c>response.failed</c> event, which the adapter forwards without an <see cref="ErrorContent"/>, and an
    /// <c>error</c> event; either can come first and either can name the wait.
    /// </summary>
    private static string? RateLimit(ChatResponseUpdate update)
    {
#pragma warning disable OPENAI001 // Experimental Responses stream types.
        if (update.RawRepresentation is StreamingResponseFailedUpdate { Response.Error: { } failure }
            && ModelRunCompletion.IsRateLimit(failure.Code.ToString(), failure.Message)) return failure.Message ?? "";
#pragma warning restore OPENAI001
        return update.Contents.OfType<ErrorContent>().FirstOrDefault(each => ModelRunCompletion.IsRateLimit(each.ErrorCode, each.Message)) is { } error
            ? error.Message ?? "" : null;
    }

    internal static bool IsPreviousResponseNotFound(Exception exception) =>
        exception is ClientResultException { Status: 400 or 404 } failure
        && failure.Message.Contains("previous_response_not_found", StringComparison.OrdinalIgnoreCase);

    internal static bool IsRetryable(ErrorContent error) =>
        (string.Equals(error.ErrorCode, "server_error", StringComparison.OrdinalIgnoreCase) || IsServiceUnavailable(error))
        && !ModelRunCompletion.IsRateLimit(error.ErrorCode, error.Message);

    // A transient 503 reported inside the stream: the evaluation gate failed one case on "Service Unavailable" while the
    // deployment's other calls in the same minutes succeeded.
    private static bool IsServiceUnavailable(ErrorContent error) =>
        error.ErrorCode is { } code && (code.Contains("service_unavailable", StringComparison.OrdinalIgnoreCase) || code.Contains("503", StringComparison.Ordinal))
        || string.Equals(error.Message?.Trim().TrimEnd('.'), "Service Unavailable", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A stream that died on the wire rather than one the caller stopped: System.ClientModel ends a read that waited
    /// longer than the network timeout with a <see cref="TaskCanceledException"/> while the caller's token is still
    /// live, and a dropped connection surfaces as an <see cref="IOException"/> or <see cref="HttpRequestException"/>.
    /// </summary>
    internal static bool IsTransportFailure(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        IOException or HttpRequestException => true,
        _ => false,
    };

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
        var resent = false;
        var limited = 0;
        var wait = TimeSpan.Zero;
        while (true)
        {
            // Waited out here, once the failed stream and its connection are released.
            if (wait > TimeSpan.Zero) await (delay ?? Task.Delay)(wait, cancellationToken);
            wait = TimeSpan.Zero;
            var committed = false;
            var retry = false;
            string? refusal = null;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await using var stream = base.GetStreamingResponseAsync(request, options, attempt.Token).GetAsyncEnumerator(attempt.Token);
            while (true)
            {
                try
                {
                    if (!await stream.MoveNextAsync()) break;
                }
                catch (Exception) when (refusal is not null && !cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception) when (!resent && !committed && IsTransportFailure(exception, cancellationToken))
                {
                    logger.LogWarning("Model stream stopped ({Failure}) before any answer; sending the request once more", exception.GetType().Name);
                    retry = resent = true;
                    break;
                }
                catch (Exception exception) when (!resent && !committed && IsPreviousResponseNotFound(exception))
                {
                    logger.LogWarning("Model request continues a response the service could not find yet; sending it once more in {Seconds} s",
                        PreviousResponseRetryDelay.TotalSeconds);
                    retry = resent = true;
                    wait = PreviousResponseRetryDelay;
                    break;
                }
                var update = stream.Current;
                if (refusal is not null)
                {
                    if (RateLimit(update) is not { } later || !NamedWait().IsMatch(later)) continue;
                    refusal = later;
                    break;
                }
                if (!resent && !committed && update.Contents.OfType<ErrorContent>().FirstOrDefault(IsRetryable) is { } error)
                {
                    logger.LogWarning("Model stream failed with {ErrorCode} before any answer; sending the request once more", error.ErrorCode);
                    retry = resent = true;
                    break;
                }
                if (limited < RateLimitWaits.Length && !committed && RateLimit(update) is { } limit)
                {
                    refusal = limit;
                    if (NamedWait().IsMatch(limit)) break;
                    attempt.CancelAfter(RefusalReadLimit);
                    continue;
                }
                committed |= update.Contents.Any(content => content is TextContent { Text.Length: > 0 } or FunctionCallContent or WebSearchToolCallContent);
                yield return update;
            }
            if (refusal is not null)
            {
                wait = RateLimitDelay(refusal, limited++);
                logger.LogWarning("The model's rate limit refused a request before any answer; sending it again in {Seconds} s", wait.TotalSeconds);
            }
            else if (!retry) yield break;
        }
    }
}
