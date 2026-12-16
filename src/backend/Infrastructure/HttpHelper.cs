using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace AzureFinOps.Dashboard.Infrastructure;

/// <summary>
/// Shared HTTP helper for all API tools — handles retry on 429/5xx, response formatting, and telemetry.
/// Eliminates duplicated retry loops, response formatting, and HttpClient instances across tools.
/// </summary>
public static partial class HttpHelper
{
    // Shared IPv4-only SocketsHttpHandler (see Ipv4HttpHandler.cs). Corp egress
    // drops IPv6 SYNs and the OS only gives up after ~21 s; forcing IPv4 here
    // matches the factory defaults wired up in Program.cs. Each attempt carries its own deadline (AttemptTimeout), so
    // a response that never comes is told apart from the caller's own cancellation.
    private static readonly HttpClient Http = new(Ipv4HttpHandler.Create())
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// How long one attempt waits for its whole response. Production Cost Management queries take 4 s at the median and
    /// at most 18 s (30 days to 16 November 2026); the only ones to reach 60 s never answered at all.
    /// </summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the first attempt of a Cost Management query or forecast waits before it is sent again. The slowest
    /// successful one took 18 s in production (745 in 30 days to 18 November 2026) and 24 s in the deployment gate, while
    /// one that hung never answered, and its retry usually answered within seconds: a 30-second first attempt sends that
    /// retry half a minute sooner. The retry keeps the full deadline, for a scope whose queries are slow.
    /// </summary>
    internal static readonly TimeSpan FirstCostQueryAttemptTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Lets a test shorten the attempt deadline for its own async flow only.</summary>
    internal static readonly AsyncLocal<TimeSpan?> AttemptTimeoutOverride = new();

    public static readonly ActivitySource Telemetry = new("AzureFinOps.AI");

    private static readonly Meter Meter = new("AzureFinOps.AI");
    private static readonly Counter<long> ThrottleRetries =
        Meter.CreateCounter<long>("finops.throttle.retries", description: "HTTP retries triggered by 429 or transient 5xx");
    // Time the caller actually spent waiting on backoff (sum of Task.Delay
    // across all retry attempts on a single call). Distinct from request
    // latency — this is pure throttle penalty.
    private static readonly Histogram<double> RetryWaitMs =
        Meter.CreateHistogram<double>("finops.http.retry_wait_ms", "ms", "Cumulative backoff wait per HTTP call");
    private static readonly Histogram<double> RequestTotalMs =
        Meter.CreateHistogram<double>("finops.http.request_total_ms", "ms", "Total time per HTTP call including retries");

    /// <summary>Optional logger plumbed from Program.cs so retries surface in
    /// the console / Application Insights traces instead of being silently
    /// counted. Null when running outside the host (tests).</summary>
    public static ILogger? Logger { get; set; }

    /// <summary>
    /// Per-turn retry status, reported to the turn's SSE stream through Activity
    /// baggage. Cost throttles carry the full deadline
    /// and whether this request will retry automatically.
    /// </summary>
    public sealed record RetryNotice(int Attempt, double WaitSeconds, string Url, string Tool, int Status,
        DateTimeOffset? RetryAtUtc = null, bool? WillRetry = null);

    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Func<RetryNotice, Task>> RetryReporters = new();

    /// <summary>
    /// Resolves the calling user's id from the per-turn Activity Baggage
    /// (<c>finops.turn.id</c> = <c>{userId}:{sessionId}</c>, stamped by ChatEndpoints
    /// before the run). Null when called outside a chat turn. Used to bind
    /// generated artifacts (scripts, decks) to their owner so the download
    /// endpoints can enforce per-user access.
    /// </summary>
    public static long? CurrentTurnUserId()
    {
        var turnKey = Activity.Current?.GetBaggageItem("finops.turn.id");
        if (string.IsNullOrEmpty(turnKey)) return null;
        var sep = turnKey.IndexOf(':');
        var uidPart = sep > 0 ? turnKey[..sep] : turnKey;
        return long.TryParse(uidPart, out var uid) ? uid : null;
    }

    private const int MaxThrottleRetries = 5;
    private const int MaxTransportRetries = 2;
    // A read with no response within AttemptTimeout is sent once more, then reported unknown.
    private const int MaxTimeoutRetries = 1;
    // A throttled cost query waits out each cooldown the service names and tries again, up to five attempts within
    // CostQueryCoordinator.MaximumAutomaticWait in total. With one retry, a busy tenant quota (12 QPU per 10 s, 60 per
    // minute) turned a one-minute wait into a missing answer (live gate, 10 November 2026).
    private const int MaxInteractiveCostAttempts = 5;

    private const int MaxRetryWaitSeconds = 60;

    private static readonly CostQueryCoordinator CostQueries = new();

    /// <summary>
    /// How many Microsoft 365 Copilot cost management requests run at once per tenant. The service throttles by request
    /// rate with a 30-second Retry-After (18 November 2026): about 20 requests sent together drew two 429s, and two at a
    /// time still drew one at the 13th daily report, so they run one at a time and a throttle pauses the rest too.
    /// </summary>
    internal const int CopilotCostConcurrency = 1;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> CopilotCostGates = new();

    internal static bool IsCopilotCostUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase)
        && (uri.AbsolutePath.StartsWith("/beta/copilot/costManagement", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.StartsWith("/v1.0/copilot/costManagement", StringComparison.OrdinalIgnoreCase));

    internal static bool IsInteractiveCostQueryUrl(string url) =>
        url.Contains("/Microsoft.CostManagement/query", StringComparison.OrdinalIgnoreCase)
        || url.Contains("/Microsoft.CostManagement/forecast", StringComparison.OrdinalIgnoreCase);

    internal const string CostManagementClientType = "AzureFinOpsAgent";

    internal static bool IsCostManagementUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Host.Equals("management.azure.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.Contains("/providers/Microsoft.CostManagement/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Sends HTTP requests with bounded retries. Cost query/forecast calls are
    /// tenant-serialized and retry once after a service deadline of at most five
    /// minutes; longer deadlines are returned without shortening them. Other
    /// retryable reads retain up to five attempts. Host cancellation interrupts waits.
    /// Returns formatted "HTTP {status}\n{body}" string for the LLM.
    /// </summary>
    public static async Task<string> SendWithRetryAsync(
        string url,
        string token,
        Activity? activity,
        string telemetryPrefix,
        HttpMethod? method = null,
        string? jsonBody = null,
        bool includeTimestamp = false,
        Dictionary<string, string>? extraHeaders = null,
        int? maxResponseChars = null,
        bool bypassCostManagementGate = false,
        int? maxAttemptsOverride = null,
        bool readOnlyPost = false,
        CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, ToolExecutionContext.Current?.CancellationToken ?? CancellationToken.None);
        // A change is sent once: repeating a PUT/PATCH after an ambiguous failure could apply it twice.
        var mutation = method == HttpMethod.Put || method == HttpMethod.Patch;
        Task<string> Send(CancellationToken requestToken) =>
            SendCoreAsync(url, token, activity, telemetryPrefix, method, jsonBody, includeTimestamp, extraHeaders,
                maxResponseChars, bypassCostManagementGate, mutation ? 1 : maxAttemptsOverride, readOnlyPost && !mutation, requestToken);
        if (IsCopilotCostUrl(url))
        {
            var gate = CopilotCostGates.GetOrAdd(CostQueryCoordinator.TenantKey(token), _ => new SemaphoreSlim(CopilotCostConcurrency));
            await gate.WaitAsync(cancellation.Token);
            try { return await Send(cancellation.Token); }
            finally { gate.Release(); }
        }
        if (!IsInteractiveCostQueryUrl(url)) return await Send(cancellation.Token);
        return await CostQueries.ExecuteAsync(CostQueryCoordinator.TenantKey(token),
            CostQueryCoordinator.RequestKey(token, (method ?? HttpMethod.Get).Method, url, jsonBody), Send, cancellation.Token,
            (retryAt, willRetry) => ReportRetryAsync(CurrentRetryReporter(), new(0, Math.Max(0, (retryAt - DateTimeOffset.UtcNow).TotalSeconds),
                url, telemetryPrefix, 429, retryAt, willRetry)),
            cacheable: method == HttpMethod.Post && readOnlyPost && IsCostManagementUrl(url));
    }

    private static Func<RetryNotice, Task>? CurrentRetryReporter()
    {
        var context = ToolExecutionContext.Current;
        var key = context?.SessionId is not null ? $"{context.UserId}:{context.SessionId}" : "";
        return RetryReporters.TryGetValue(key, out var report) ? report : null;
    }

    private static async Task ReportRetryAsync(Func<RetryNotice, Task>? report, RetryNotice notice)
    {
        if (report is null) return;
        try { await report(notice); }
        catch (Exception exception)
        {
            Logger?.LogWarning("SSE retry status could not be emitted for {Tool}: {ErrorType}", notice.Tool, exception.GetType().Name);
        }
    }

    private static async Task<string> SendCoreAsync(
        string url,
        string token,
        Activity? activity,
        string telemetryPrefix,
        HttpMethod? method = null,
        string? jsonBody = null,
        bool includeTimestamp = false,
        Dictionary<string, string>? extraHeaders = null,
        int? maxResponseChars = null,
        bool bypassCostManagementGate = false,
        int? maxAttemptsOverride = null,
        bool readOnlyPost = false,
        CancellationToken cancellationToken = default)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, ToolExecutionContext.Current?.CancellationToken ?? CancellationToken.None);
        var requestToken = cancellation.Token;
        requestToken.ThrowIfCancellationRequested();
        method ??= HttpMethod.Get;
        // Reading twice changes nothing: a GET, or a POST the caller vouches is a read (QueryAzure's read-only allowlist,
        // a Log Analytics query).
        var read = method == HttpMethod.Get || method == HttpMethod.Post && readOnlyPost;
        var attemptTimeout = AttemptTimeoutOverride.Value ?? AttemptTimeout;
        var firstAttemptTimeout = AttemptTimeoutOverride.Value is null && IsInteractiveCostQueryUrl(url)
            ? FirstCostQueryAttemptTimeout
            : attemptTimeout;

        var totalSw = Stopwatch.StartNew();
        var totalWaitSec = 0.0;
        var retryCount = 0;
        var transportRetries = 0;
        var timeoutRetries = 0;
        HttpResponseMessage res = null!;

        // Resolve the per-turn SSE reporter ONCE up front — used for queue waits,
        // in-flight heartbeats, and retry backoffs alike. Returns no-op when absent.
        var report = CurrentRetryReporter();
        // Never fall back from an exact turn key to a user-level match. A
        // scheduled job and an interactive chat can run concurrently for one
        // user; user-level routing can inject a job's retry details into the
        // wrong conversation. Missing baggage means no SSE status event.

        // Gate Cost Management / Consumption / Billing calls behind a small global
        // semaphore (2 concurrent). Without this, parallel QueryAzure calls fan-fire
        // /query calls that all collide on the
        // per-tenant throttle. While queued we emit cooling_down so the UI shows
        // "waiting in queue" instead of a frozen tool row. The opt-out is ONLY
        // valid for read-only metadata GETs issued by bounded aggregate tools;
        // it can never bypass query/forecast serialization or method security.
        {
            var maxAttempts = Math.Clamp(
                maxAttemptsOverride ?? (IsInteractiveCostQueryUrl(url)
                    ? MaxInteractiveCostAttempts
                    : MaxThrottleRetries),
                1,
                MaxThrottleRetries);
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                using var req = new HttpRequestMessage(method, url);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Add("User-Agent", "FinOps-Dashboard/1.0");
                // Cost Management rate-limits callers by client type as well as by tenant, scope and QPU. Without a
                // ClientType header a request draws on the default client-type quota, which answered 429 with 0 left
                // (18 November 2026) while one naming its client had 1,995 left, and every Cost Management query that
                // never answered followed such throttling.
                if (IsCostManagementUrl(url)) req.Headers.TryAddWithoutValidation("ClientType", CostManagementClientType);

                if (extraHeaders is not null)
                    foreach (var (key, value) in extraHeaders)
                        req.Headers.TryAddWithoutValidation(key, value);

                if (jsonBody is not null)
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                // Heartbeat: if the request itself takes >5s (slow CM backend, async report
                // generation, etc.) emit periodic cooling_down events keyed by url so the
                // UI ghost row stays alive instead of looking frozen. Runs concurrently
                // with the actual request; cancelled the instant the response arrives.
                using var hbCts = new CancellationTokenSource();
                var heartbeat = report is null ? Task.CompletedTask : Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(5000, hbCts.Token);
                        while (!hbCts.IsCancellationRequested)
                        {
                            try { await report(new(0, 6, url, telemetryPrefix + " (slow)", 0)); }
                            catch (Exception emitEx) { Logger?.LogWarning(emitEx, "SSE slow emit failed for {Tool}", telemetryPrefix); }
                            await Task.Delay(5000, hbCts.Token);
                        }
                    }
                    catch (OperationCanceledException) { /* expected on response */ }
                }, hbCts.Token);

                var thisAttemptTimeout = timeoutRetries == 0 ? firstAttemptTimeout : attemptTimeout;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
                deadline.CancelAfter(thisAttemptTimeout);
                try
                {
                    res = await Http.SendAsync(req, deadline.Token);
                }
                // A read whose connection dropped is sent again; changes are never re-sent.
                catch (HttpRequestException) when (read && transportRetries < MaxTransportRetries
                    && attempt < maxAttempts - 1 && !requestToken.IsCancellationRequested)
                {
                    transportRetries++;
                    retryCount++;
                    Logger?.LogWarning("HTTP transport retry {Tool} attempt={Attempt}", telemetryPrefix, attempt + 1);
                    await Task.Delay(TimeSpan.FromSeconds(transportRetries), requestToken);
                    continue;
                }
                // So is a read that got no response before its deadline: the request was not at fault, and a hung read
                // otherwise failed for good (a Cost Management query, live quality report, 16 November 2026).
                catch (OperationCanceledException) when (read && !requestToken.IsCancellationRequested
                    && timeoutRetries < MaxTimeoutRetries && attempt < maxAttempts - 1)
                {
                    timeoutRetries++;
                    retryCount++;
                    Logger?.LogWarning("HTTP timeout retry {Tool} attempt={Attempt} timeoutSec={Timeout:F0}", telemetryPrefix, attempt + 1, thisAttemptTimeout.TotalSeconds);
                    await Task.Delay(TimeSpan.FromSeconds(timeoutRetries), requestToken);
                    continue;
                }
                catch (OperationCanceledException exception) when (!requestToken.IsCancellationRequested)
                {
                    throw new TimeoutException(
                        $"The service sent no response within {(timeoutRetries > 0 && firstAttemptTimeout != attemptTimeout ? $"{firstAttemptTimeout.TotalSeconds:F0} and {attemptTimeout.TotalSeconds:F0}" : $"{thisAttemptTimeout.TotalSeconds:F0}")} seconds{(timeoutRetries > 0 ? ", on either attempt" : "")}, so the result is unknown.",
                        exception);
                }
                finally
                {
                    hbCts.Cancel();
                    try { await heartbeat; } catch { /* heartbeat already swallows */ }
                }

                // Retry on 429 (throttle) and transient 5xx (502/503/504 — typical ARM regional
                // failover or backend hiccups). Other non-success codes return to the caller.
                var status = (int)res.StatusCode;
                var isThrottle = status == 429;
                var costThrottle = isThrottle && IsInteractiveCostQueryUrl(url);
                var isTransientServer = status == 502 || status == 503 || status == 504;
                if (!isThrottle && !isTransientServer) break;
                var waitSeconds = ResolveRetryAfterSeconds(res, attempt, costThrottle);
                DateTimeOffset? retryAt = null;
                if (costThrottle)
                {
                    // Final only when the attempts or the total automatic wait would run out, so the user sees a countdown
                    // and gets the data rather than a 429 after the first busy minute.
                    var final = attempt == maxAttempts - 1
                        || totalWaitSec + waitSeconds > CostQueryCoordinator.MaximumAutomaticWait.TotalSeconds;
                    retryAt = CostQueries.RecordThrottle(CostQueryCoordinator.TenantKey(token), waitSeconds, final);
                    if (final)
                    {
                        await ReportRetryAsync(report, new(attempt + 1, waitSeconds, url, telemetryPrefix, status, retryAt, false));
                        break;
                    }
                }
                if (attempt == maxAttempts - 1) break; // last attempt — return as-is to caller

                totalWaitSec += waitSeconds;
                retryCount++;
                var reason = isThrottle ? "429" : status.ToString();
                activity?.SetTag($"{telemetryPrefix}.retry_{attempt}", $"{reason}, waiting {waitSeconds:F0}s");
                ThrottleRetries.Add(1,
                    new KeyValuePair<string, object?>("status", reason),
                    new KeyValuePair<string, object?>("tool", telemetryPrefix));
                // Loud log so silent throttling can never hide a 60-second wait
                // again. Prefix matches the tool/scope tag in App Insights.
                Logger?.LogWarning("HTTP retry {Tool} attempt={Attempt} status={Status} waitSec={Wait:F1} url={Url}",
                    telemetryPrefix, attempt + 1, reason, waitSeconds, url);
                // The SSE reporter is keyed by the "finops.turn.id" baggage
                // (userId:sessionId) that ChatEndpoints stamps before the run.
                await ReportRetryAsync(report, new(attempt + 1, waitSeconds, url, telemetryPrefix, status,
                    retryAt, costThrottle ? true : null));
                res.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(waitSeconds), requestToken);
            }
        }

        using var completedResponse = res;
        var responseBody = await res.Content.ReadAsStringAsync(requestToken);
        totalSw.Stop();

        RequestTotalMs.Record(totalSw.Elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("tool", telemetryPrefix),
            new KeyValuePair<string, object?>("status", (int)res.StatusCode));
        if (retryCount > 0)
        {
            ToolExecutionContext.MarkRetry();
            RetryWaitMs.Record(totalWaitSec * 1000.0,
                new KeyValuePair<string, object?>("tool", telemetryPrefix));
            Logger?.LogWarning("HTTP retried {Tool} retries={Retries} totalWaitSec={Wait:F1} totalMs={Total:F0} url={Url}",
                telemetryPrefix, retryCount, totalWaitSec, totalSw.Elapsed.TotalMilliseconds, url);
            activity?.SetTag($"{telemetryPrefix}.total_retries", retryCount);
            activity?.SetTag($"{telemetryPrefix}.total_wait_sec", totalWaitSec);
        }

        activity?.SetTag($"{telemetryPrefix}.status_code", (int)res.StatusCode);
        activity?.SetTag($"{telemetryPrefix}.response_length", responseBody.Length);
        activity?.SetTag($"{telemetryPrefix}.result", res.IsSuccessStatusCode ? "success" : "http_error");

        if (!res.IsSuccessStatusCode)
            activity?.SetStatus(ActivityStatusCode.Error, $"HTTP {(int)res.StatusCode}");

        var result = $"HTTP {(int)res.StatusCode} {res.StatusCode}\n";
        if (includeTimestamp)
            result += $"Current UTC time: {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}\n";
        // Asynchronous ARM/Graph operations return where to poll; without it the model cannot learn the final state. ETag is
        // the version a later If-Match must name (a Copilot spending policy carries it only in this header).
        foreach (var header in new[] { "Azure-AsyncOperation", "Location", "Retry-After", "ETag" })
            if (res.Headers.TryGetValues(header, out var values)) result += $"{header}: {string.Join(", ", values)}\n";

        if (maxResponseChars.HasValue && responseBody.Length > maxResponseChars.Value)
        {
            result += responseBody[..maxResponseChars.Value];
            result += $"\n\n[PARTIAL RESULT: showing first {maxResponseChars.Value / 1024}KB of {responseBody.Length / 1024}KB. Narrow or aggregate the query before making a complete-coverage claim.]";
        }
        else
        {
            result += responseBody;
        }

        return result;
    }

    /// <summary>
    /// Uses the longest Cost Management or standard Retry-After deadline, without
    /// clamping a service-specified wait. Missing cost headers default to 60 seconds;
    /// other requests use bounded exponential backoff with jitter.
    /// </summary>
    internal static double ResolveRetryAfterSeconds(HttpResponseMessage res, int attempt, bool costQuery = false)
    {
        var serviceWait = 0d;
        foreach (var header in res.Headers.Where(header =>
            (header.Key.StartsWith("x-ms-ratelimit-microsoft.costmanagement-", StringComparison.OrdinalIgnoreCase)
                && header.Key.EndsWith("-retry-after", StringComparison.OrdinalIgnoreCase))
            || header.Key.Equals("x-ms-ratelimit-microsoft.consumption-retry-after", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var value in header.Value)
                if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                    && double.IsFinite(seconds) && seconds > serviceWait)
                    serviceWait = seconds;
        }

        var standard = res.Headers.RetryAfter?.Delta?.TotalSeconds
                    ?? res.Headers.RetryAfter?.Date?.Subtract(DateTimeOffset.UtcNow).TotalSeconds;
        var requestedWait = Math.Max(serviceWait, standard ?? 0);
        if (requestedWait > 0) return Math.Max(requestedWait, 1);
        if (costQuery) return 60;

        // Fallback: exponential backoff with small jitter to avoid lockstep retries.
        var backoff = Math.Pow(2, attempt + 1); // 2, 4, 8, 16, 32
        var jitter = Random.Shared.NextDouble(); // 0..1s
        return Math.Min(backoff + jitter, MaxRetryWaitSeconds);
    }

    /// <summary>
    /// Returns a standardized 401 error message when a token is missing.
    /// </summary>
    public static string TokenMissing(string tokenName, Activity? activity, string telemetryPrefix, string? graphTier = null,
        bool refused = false)
    {
        activity?.SetTag($"{telemetryPrefix}.result", refused ? "token_refused" : "not_connected");
        activity?.SetStatus(ActivityStatusCode.Error, $"{tokenName} not connected");
        var tiers = tokenName switch
        {
            "LogAnalyticsToken" => new[] { "loganalytics" },
            "StorageToken" => ["storage"],
            "CopilotCostToken" => ["copilotcost"],
            "CopilotChangesToken" => ["copilotchanges"],
            "GitHubToken" => [GitHubConnect],
            "GraphToken" => graphTier switch
            {
                null => ["licenses", "chargeback"],
                "licenses" => ["licenses"],
                "chargeback" => ["chargeback"],
                _ => throw new ArgumentOutOfRangeException(nameof(graphTier))
            },
            _ => ["base"]
        };
        var gitHub = tokenName == "GitHubToken";
        return "HTTP 401 Unauthorized\n" + System.Text.Json.JsonSerializer.Serialize(new
        {
            error = new
            {
                code = "consent_required",
                resource = tokenName,
                message = gitHub && refused
                    ? "GitHub no longer accepts this GitHub connection: its access was revoked or has expired there, so the read failed and what it holds is unknown. The user connects their GitHub account again with the button below; an existing Azure connection need not be disconnected."
                    : gitHub
                    ? "GitHub is not connected in this browser session, so nothing was sent. The user connects their GitHub account with the button below; an existing Azure connection need not be disconnected."
                    : "The required resource token is unavailable. Grant the matching delegated access below; an existing Azure connection need not be disconnected."
            },
            authActions = tiers.Select(tier => new { label = ConsentLabels[tier], href = ConsentHref(tier) }),
            recovery = gitHub
                ? "For HTTP 403 or 404 from GitHub, check the GitHub App's installation and the user's GitHub role instead; connecting again grants neither."
                : "For HTTP 403, check the user's resource RBAC instead; reconnecting does not grant Azure roles. Graph licenses and chargeback are separate use cases."
        });
    }

    /// <summary>The consent key of the GitHub connection, which is a GitHub sign-in of its own rather than an Entra tier.</summary>
    internal const string GitHubConnect = "github";

    private static readonly IReadOnlyDictionary<string, string> ConsentLabels = new Dictionary<string, string>
    {
        ["base"] = "Connect Azure",
        ["loganalytics"] = "Grant Log Analytics access",
        ["storage"] = "Grant Storage access",
        ["licenses"] = "Grant license reporting access",
        ["chargeback"] = "Grant cost allocation access",
        ["copilotcost"] = "Grant Copilot cost access",
        ["copilotchanges"] = "Grant Copilot cost changes",
        [GitHubConnect] = "Connect GitHub"
    };

    internal static string ConsentLabel(string tier) => ConsentLabels[tier];

    /// <summary>The host's own route that grants a consent key: an Entra tier, or the GitHub sign-in.</summary>
    internal static string ConsentHref(string tier) => tier == GitHubConnect ? "/auth/github" : "/auth/microsoft?tier=" + tier;

    /// <summary>
    /// The allow-listed consent buttons a tool result asks for: a consent_required 401 as the whole result, or as one url's
    /// part of a multi-url QueryAzure result ("[n] url", then "HTTP 401 ...", then its JSON). Only the host's own consent
    /// routes are returned, with the host's labels, whatever the JSON says.
    /// </summary>
    internal static object[] ConsentActions(string? response)
    {
        if (response is null) return [];
        if (response.StartsWith("HTTP 401 ", StringComparison.Ordinal))
            return ConsentActionsIn(response[(response.IndexOf('\n') + 1)..]);
        var lines = response.Split('\n');
        var actions = new List<object>();
        for (var index = 0; index + 2 < lines.Length; index++)
            if (FanOutItem().IsMatch(lines[index]) && lines[index + 1].StartsWith("HTTP 401 ", StringComparison.Ordinal))
                actions.AddRange(ConsentActionsIn(lines[index + 2]));
        return [.. actions.Distinct()];
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\[\d+\] \S")]
    private static partial System.Text.RegularExpressions.Regex FanOutItem();

    private static object[] ConsentActionsIn(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (document.RootElement.GetProperty("error").GetProperty("code").GetString() != "consent_required") return [];
            return document.RootElement.GetProperty("authActions").EnumerateArray().Select(action => action.GetProperty("href").GetString())
                .Select(href => ConsentLabels.FirstOrDefault(pair => href == ConsentHref(pair.Key)))
                .Where(pair => pair.Key is not null).Select(pair => (object)new { label = pair.Value, href = ConsentHref(pair.Key) }).ToArray();
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException) { return []; }
    }

    /// <summary>
    /// Centralised method-policy for all pass-through HTTP tools (Azure ARM, Microsoft Graph, etc.).
    /// Allows GET/POST/PUT/PATCH. Blocks DELETE at the code level — the user's RBAC role is the
    /// effective access boundary for everything else.
    /// Returns the parsed <see cref="HttpMethod"/>, or a ready-to-return error string when the
    /// method is rejected. Callers do: <c>var (m, err) = HttpHelper.ResolveMethod(...); if (err != null) return err;</c>
    /// </summary>
    public static (HttpMethod? Method, string? ErrorResponse) ResolveMethod(
        string? method,
        Activity? activity,
        string telemetryPrefix)
    {
        var normalized = (method ?? "GET").Trim().ToUpperInvariant();

        if (normalized == "DELETE")
        {
            activity?.SetTag($"{telemetryPrefix}.result", "blocked_delete");
            activity?.SetStatus(ActivityStatusCode.Error, "DELETE blocked");
            return (null, "HTTP 403 Forbidden\nThis agent does not perform DELETE operations. Generate a script via GenerateScript for the user to review and run themselves.");
        }

        var resolved = normalized switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "PATCH" => HttpMethod.Patch,
            _ => null
        };

        if (resolved is null)
        {
            activity?.SetTag($"{telemetryPrefix}.result", "invalid_method");
            activity?.SetStatus(ActivityStatusCode.Error, "Invalid method");
            return (null, $"HTTP 400 BadRequest\nInvalid method: '{method}'. Allowed: GET, POST, PUT, PATCH.");
        }

        return (resolved, null);
    }
}
