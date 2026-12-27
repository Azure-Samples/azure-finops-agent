using AzureFinOps.Dashboard.AI;
using AzureFinOps.Dashboard.Auth;
using AzureFinOps.Dashboard.Infrastructure;
using AzureFinOps.Dashboard.Observability;
using AzureFinOps.Dashboard.AI.Runtime;

#pragma warning disable GHCP001

namespace AzureFinOps.Dashboard.Jobs;

/// <summary>
/// Runs user-defined scheduled jobs (prompt + cadence) as background agent
/// turns in each job's dedicated conversation. Ticks every minute, finds
/// due jobs, and executes them sequentially (jobs are rare; sequential keeps
/// AOAI + ARM pressure trivial).
///
/// Auth: delegated-only. Each run self-hydrates the user's ARM (+ optional
/// Graph/LA/Storage) access tokens from the persisted MSAL refresh token via
/// <see cref="SessionTokenStore.ExchangeRefreshTokenForResource"/>. This is
/// deliberate — the in-memory <see cref="UserTokens"/> bag is EMPTY after a
/// container restart and <see cref="TenantTokenRefresher"/> only tops up
/// tokens that already exist, so a scheduler that merely read the bag would
/// silently run unauthenticated after every deploy. If the ARM refresh fails
/// (consent revoked, password change, CA policy) the job pauses with status
/// <c>auth_expired</c> instead of burning runs.
///
/// Safety: shares the one-turn-per-session gate with chat
/// (<see cref="ChatEndpoints.TryBeginTurn"/>) so a run can never race a live
/// chat turn in the same session; preserves the user's CurrentSessionId
/// (session acquisition repoints it as a side effect — without restore, a 3 AM
/// run would hijack which conversation the user sees next morning); tool
/// surface is identical to chat (GET/POST/PUT/PATCH, DELETE blocked).
/// </summary>
public sealed class JobScheduler : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(10);
    private const int MaxConsecutiveFailures = 5;

    private readonly JobStore _store;
    private readonly AiTelemetry _telemetry;
    private readonly AgentSessionFactory _factory;
    private readonly SessionTokenStore _tokenStore;
    private readonly PersistentIdentity _identity;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<JobScheduler> _logger;

    public JobScheduler(
        JobStore store,
        AiTelemetry telemetry,
        AgentSessionFactory factory,
        SessionTokenStore tokenStore,
        PersistentIdentity identity,
        IHttpClientFactory httpFactory,
        ILogger<JobScheduler> logger)
    {
        _store = store;
        _telemetry = telemetry;
        _factory = factory;
        _tokenStore = tokenStore;
        _identity = identity;
        _httpFactory = httpFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish startup before the first sweep.
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SweepAsync(stoppingToken); }
            catch (Exception ex) { _logger.LogWarning(ex, "JobScheduler sweep failed"); }

            try { await Task.Delay(TickInterval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var job in _store.DueJobs(now))
        {
            if (ct.IsCancellationRequested) return;

            if (job.ExpiresUtc <= now)
            {
                job.Enabled = false;
                job.LastStatus = "expired";
                _store.Save();
                _logger.LogInformation("Job {JobId} '{Name}' expired; disabled", job.Id, job.Name);
                continue;
            }

            await RunJobAsync(job, ct);
        }
    }

    /// <summary>Executes one job run end-to-end. Public so the "Run now"
    /// endpoint can trigger a run without waiting for the next tick.</summary>
    public async Task RunJobAsync(ScheduledJob job, CancellationToken ct)
    {
        // Reentrancy guard: "Run now" can race the minute sweep (or a second
        // click). Without this, two concurrent runs could both create a session
        // for a first-run job (orphaning one) and double-spend LLM turns.
        if (!_runningJobs.TryAdd(job.Id, 0)) return;
        try
        {
            await RunJobCoreAsync(job, ct);
        }
        finally
        {
            _runningJobs.TryRemove(job.Id, out _);
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _runningJobs = new();

    private async Task RunJobCoreAsync(ScheduledJob job, CancellationToken ct)
    {
        // Reschedule FIRST so a crash mid-run can't produce a hot retry loop.
        job.NextRunUtc = DateTimeOffset.UtcNow.AddMinutes(job.IntervalMinutes);
        _store.Save();

        // 1) Hydrate delegated tokens from the exact tenant-and-object-bound
        // identity the job was created under. Legacy OID-only jobs fail closed.
        if (string.IsNullOrEmpty(job.EntraOid) || string.IsNullOrEmpty(job.EntraTenantId))
        {
            job.Enabled = false;
            MarkFailure(job, "auth_expired", "Reconnect Azure and recreate this job to restore tenant-bound ownership.");
            return;
        }

        var record = _identity.LoadByPrincipal(job.EntraTenantId, job.EntraOid);
        if (record is not null
            && (!string.Equals(record.Oid, job.EntraOid, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(record.TenantId, job.EntraTenantId, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogError("Job {JobId}: identity record mismatch — refusing to run", job.Id);
            MarkFailure(job, "auth_expired", "Identity mismatch — reconnect Azure to resume this job.");
            return;
        }
        if (record is null || string.IsNullOrEmpty(record.RefreshToken))
        {
            MarkFailure(job, "auth_expired", "No stored Azure connection — reconnect Azure to resume this job.");
            return;
        }

        var tokens = _telemetry.UserTokens.GetOrAdd(job.UserId, id => new UserTokens { UserId = id });
        await tokens.RefreshLock.WaitAsync(ct);
        try
        {
            var armOk = await HydrateAsync(record, TenantTokenRefresher.ScopeArm,
                v => { tokens.AzureToken = v.Token; tokens.AzureTokenExpiry = v.Expiry; });
            if (!armOk)
            {
                MarkFailure(job, "auth_expired", "Azure token refresh failed — reconnect Azure to resume this job.");
                return;
            }
            // Best-effort extras: only for consented add-on tiers (unconsented
            // scopes are guaranteed HTTP 400s — see SessionTokenStore gating).
            var tiers = record.GraphTier ?? "";
            if (tiers.Contains("licenses") || tiers.Contains("chargeback"))
                await HydrateAsync(record, TenantTokenRefresher.ScopeGraph,
                    v => { tokens.GraphToken = v.Token; tokens.GraphTokenExpiry = v.Expiry; });
            if (tiers.Contains("loganalytics"))
                await HydrateAsync(record, TenantTokenRefresher.ScopeLogAnalytics,
                    v => { tokens.LogAnalyticsToken = v.Token; tokens.LogAnalyticsTokenExpiry = v.Expiry; });
            if (tiers.Contains("storage"))
                await HydrateAsync(record, TenantTokenRefresher.ScopeStorage,
                    v => { tokens.StorageToken = v.Token; tokens.StorageTokenExpiry = v.Expiry; });
            if (tiers.Contains("copilotcost"))
                await HydrateAsync(record, TenantTokenRefresher.ScopeCopilotCost,
                    v => { tokens.CopilotCostToken = v.Token; tokens.CopilotCostTokenExpiry = v.Expiry; });
            // Never the copilotchanges write token: a run can only propose a change, which runs after the user approves
            // it in the conversation. The Graph tokens above can carry its scopes too (Entra issues every granted Graph
            // scope), and QueryAzure's GET-only Graph rule keeps an unattended run from writing with them.
        }
        finally
        {
            tokens.RefreshLock.Release();
        }

        // The same connection block a chat turn starts with: the APIs these tokens reach and the subscriptions with their
        // offer quotaId (an unsupported offer, not a reporting delay, explains empty cost data). The run block below
        // carries the date and time, in UTC, since no browser reports the owner's time zone here.
        var (subscriptions, managementGroups) = await AzureSessionEndpoints.DiscoverScopesAsync(_httpFactory.CreateClient(), tokens.AzureToken!, _logger, ct);
        var connectionContext = ChatEndpoints.ConnectionContext(ChatEndpoints.ConnectedApis(tokens),
            subscriptions.Count + managementGroups.Count > 0 ? AzureSessionEndpoints.ScopeContext(subscriptions, managementGroups) : null,
            job.EntraTenantId, job.EntraOid);

        // Keep the janitor from evicting this user's state mid-run.
        UserStateJanitor.LastSeenUtc[job.UserId] = DateTimeOffset.UtcNow;

        // 2) Acquire the job's dedicated session — WITHOUT hijacking the user's
        // current conversation (session acquisition repoints CurrentSessionId).
        var hadCurrent = _telemetry.CurrentSessionId.TryGetValue(job.UserId, out var prevCurrent);
        AgentConversation session;
        try
        {
            if (!string.IsNullOrEmpty(job.SessionId))
            {
                try
                {
                    session = await _factory.GetOrResumeAsync(
                        job.UserId, job.SessionId, job.UserLogin,
                        job.EntraTenantId, job.EntraOid);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Job {JobId}: resume of session {SessionId} failed; creating fresh", job.Id, job.SessionId);
                    session = await _factory.CreateNewAsync(
                        job.UserId, job.UserLogin, job.EntraTenantId, job.EntraOid);
                }
            }
            else
            {
                session = await _factory.CreateNewAsync(
                    job.UserId, job.UserLogin, job.EntraTenantId, job.EntraOid);
            }
        }
        finally
        {
            // Restore the user's real current conversation.
            if (hadCurrent && prevCurrent is not null) _telemetry.CurrentSessionId[job.UserId] = prevCurrent;
            else _telemetry.CurrentSessionId.TryRemove(job.UserId, out _);
        }

        if (job.SessionId != session.SessionId)
        {
            job.SessionId = session.SessionId;
            // Label the backing conversation so it's recognizable in the sidebar.
            _telemetry.SaveTitle(session.SessionId, $"⚙ Job · {job.Name}");
            _store.Save();
        }

        // 3) One turn per session — never race a live chat turn.
        if (!ChatEndpoints.TryBeginTurn(session.SessionId, job.UserId, session, out var turn))
        {
            job.LastStatus = "busy";
            job.NextRunUtc = DateTimeOffset.UtcNow.AddMinutes(2); // retry shortly
            _store.Save();
            _logger.LogInformation("Job {JobId}: session {SessionId} busy with a live turn; retrying in 2 min", job.Id, session.SessionId);
            return;
        }

        try
        {
            turn.IsScheduled = true;
            var outcome = await RunTurnAsync(job, session, turn, connectionContext, ct);
            turn.JobOutcome = outcome;
            // A deploy, restart or scale-in cancels the host token mid-run. That is
            // the platform interrupting us, not the job failing — counting it would
            // spend one of the five strikes that auto-pause the schedule, so a few
            // deploys in a row could silently disable a perfectly healthy job.
            // Observed in production: run #63 landed as status=error 30ms after
            // "Application is shutting down", with its token refresh already 200 OK.
            if (!outcome.Succeeded && ct.IsCancellationRequested)
            {
                _logger.LogInformation(
                    "Job {JobId} '{Name}' interrupted by shutdown mid-run; not counted as a failure, retrying next tick",
                    job.Id, job.Name);
                return;
            }
            JobRunOutcome.Apply(job, outcome, DateTimeOffset.UtcNow);
            if (job.Enabled && !turn.CancellationToken.IsCancellationRequested && job.RunCount - job.LastCompactedRun >= 20)
            {
                // A fresh model context; the run prompt carries the latest bounded result forward.
                try
                {
                    session.Compact();
                    job.LastCompactedRun = job.RunCount;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    job.Enabled = false;
                    job.LastSummary = "Run result retained. Schedule paused because history compaction could not be verified.";
                    _logger.LogWarning("Job history maintenance failed: {ErrorType}", exception.GetType().Name);
                }
            }
            _store.Save();
            _logger.LogInformation("Job {JobId} '{Name}' run #{Run} status={Status}", job.Id, job.Name, job.RunCount, job.LastStatus);
        }
        finally
        {
            if (!await ChatEndpoints.EndTurnAsync(turn))
                _logger.LogWarning("Job turn remains quarantined until execution stops.");
        }
    }

    /// <summary>Sends the job prompt into the session and waits for the turn to
    /// go idle or fail, with a hard timeout. Returns (success, answer-summary).</summary>
    private async Task<JobRunOutcome> RunTurnAsync(ScheduledJob job, AgentConversation session, TurnExecution turn, string connectionContext, CancellationToken ct)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var buf = new System.Text.StringBuilder();
        var bufLock = new object();

        using var sub = session.On(evt =>
        {
            if (evt is MessageDeltaEvent ad && !string.IsNullOrEmpty(ad.Content))
                lock (bufLock) { buf.Append(ad.Content); }
            else if (evt is AssistantMessageEvent am && !string.IsNullOrWhiteSpace(am.Content))
                lock (bufLock) { buf.Clear(); buf.Append(am.Content); }
            else if (evt is TurnIdleEvent)
                done.TrySetResult(true);
            else if (evt is TurnErrorEvent err)
            {
                lock (bufLock) { buf.Clear(); buf.Append(err.Message); }
                done.TrySetResult(false);
            }
            return Task.CompletedTask;
        });

        var cadence = job.IntervalMinutes switch
        {
            15 => "every 15 minutes",
            60 => "hourly",
            1440 => "daily",
            10080 => "weekly",
            _ => $"every {job.IntervalMinutes} min",
        };
        // The connection block is sent once per model context, as in chat.
        if (session.StartsFreshContext) ChatEndpoints.ClearSessionContext(session.SessionId);
        var context = ChatEndpoints.NewConnectionContext(session.SessionId, connectionContext);
        var prompt = (context is null ? "" : context + "\n") +
            (_factory.AnswerPreferences is { } preferences ? preferences + "\n" : "") +
            $"[SCHEDULED JOB RUN — '{job.Name}' — run #{job.RunCount + 1}, cadence {cadence}, {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC. " +
            "This is an automated background run; no human is watching live. Produce a complete, CONCISE answer — lead with what changed since the last run if prior runs exist in this conversation. " +
            "Read fresh evidence for the entire declared scope. Prior runs are context, never proof nothing changed. " +
            "After source tools finish call ReportJobOutcome with status, summary, exact evidence tool names, source dataAsOfUtc when known, and any retry deadline. " +
            "Use blocked or partial when access, throttling, stale data, or incomplete coverage prevents success. Use action_required when the blocker will not clear by waiting (a subscription offer Cost Management does not support, a missing role or consent, a deleted scope): the scheduler then pauses the job until the user fixes it. Use goal_achieved only when verified; the scheduler will pause automatically. " +
            $"Latest bounded result: {job.LastSummary ?? "none"}.]\n" +
            job.Prompt;

        try
        {
            await session.SendAsync(prompt);
        }
        catch (Exception ex)
        {
            return JobRunOutcome.Failed($"Send failed: {ex.GetType().Name}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RunTimeout);
        try
        {
            var ok = await done.Task.WaitAsync(timeout.Token);
            string answer;
            lock (bufLock) { answer = buf.ToString(); }
            answer = answer.Trim();
            var summary = answer.Length > 200 ? answer[..200] + "…" : answer;
            if (!ok) return JobRunOutcome.Failed(summary.Length > 0 ? summary : "Session error.");
            return JobRunOutcome.Validate(turn.JobOutcome, turn, answer, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            var confirmed = await turn.AbortAsync(ct.IsCancellationRequested ? "interrupted" : "timeout");
            return JobRunOutcome.Failed(confirmed ? "Run cancelled after interruption or timeout; review partial results."
                : "Run interrupted; session quarantined until execution stops.");
        }
    }

    private async Task<bool> HydrateAsync(
        IdentityRecord record,
        string scope,
        Action<(string Token, DateTimeOffset Expiry)> apply)
    {
        try
        {
            var http = _httpFactory.CreateClient();
            var result = await _tokenStore.ExchangeRefreshTokenForResource(http, record.RefreshToken!, scope, record.TenantId);
            if (result is null) return false;
            apply((result.Value.Token, result.Value.Expiry));
            if (!string.IsNullOrEmpty(result.Value.RotatedRefreshToken) && result.Value.RotatedRefreshToken != record.RefreshToken)
            {
                await _identity.UpdateRefreshTokenAsync(
                    record.TenantId, record.Oid, result.Value.RotatedRefreshToken);
                record.RefreshToken = result.Value.RotatedRefreshToken;
            }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Job token hydration failed for scope prefix {Scope}", scope.Split(' ')[0]);
            return false;
        }
    }

    private void MarkFailure(ScheduledJob job, string status, string summary)
    {
        job.LastRunUtc = DateTimeOffset.UtcNow;
        job.LastStatus = status;
        job.LastSummary = summary;
        job.ConsecutiveFailures++;
        if (status == "auth_expired" || job.ConsecutiveFailures >= MaxConsecutiveFailures)
            job.Enabled = false; // paused until the user re-connects / re-enables
        _store.Save();
        _logger.LogWarning("Job {JobId} '{Name}' failed: {Status} — {Summary}", job.Id, job.Name, status, summary);
    }
}
