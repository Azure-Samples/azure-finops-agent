export function createRequestProgress(event, now = Date.now(), service = "Service") {
  const suppliedDeadline = Date.parse(event.retryAtUtc || "");
  const suppliedWait = Number(event.waitSeconds);
  const wait = Number.isFinite(suppliedWait) ? Math.max(0, suppliedWait) : 0;
  const deadline = Number.isFinite(suppliedDeadline) ? suppliedDeadline : now + wait * 1000;
  return {
    service,
    status: Number(event.status) || 0,
    attempt: Number(event.attempt) || 0,
    willRetry: event.willRetry !== false,
    deadline,
    retryAtUtc: Number.isFinite(suppliedDeadline) ? event.retryAtUtc : new Date(deadline).toISOString(),
    startedAt: now,
    initialWait: wait,
    toolCallId: event.toolCallId || null,
    url: event.url || "",
    tool: event.tool || "",
  };
}

export function describeRequestProgress(progress, now = Date.now()) {
  const remaining = Math.max(0, Math.ceil((progress.deadline - now) / 1000));
  const retryTime = new Date(progress.deadline).toLocaleTimeString(undefined, {
    hour: "2-digit", minute: "2-digit", second: "2-digit", timeZoneName: "short",
  });
  const billing = /microsoft\.costmanagement\b/i.test(progress.url)
    || /cost management|forecast api|cost exports|cost views/i.test(progress.service);
  const explanation = progress.status === 429
    ? billing
      ? "Azure rate-limits its shared billing service. We honor its retry deadline."
      : `${progress.service} is rate limited. We honor the service's retry deadline.`
    : progress.status === 0
      ? "This response is taking a little longer. This is not a new throttling response."
      : `${progress.service} is temporarily unavailable (HTTP ${progress.status}). This is a service response, not a rate-limit response.`;
  const common = {
    explanation,
    badge: progress.status ? `HTTP ${progress.status}` : "Waiting",
    remaining,
    countdown: remaining < 60 ? `${remaining}s` : `${Math.floor(remaining / 60)}m ${String(remaining % 60).padStart(2, "0")}s`,
    retryAtUtc: progress.retryAtUtc,
    retryTime,
    percent: null,
    resourceNote: billing
      ? "This wait does not stop your Azure resources or reduce their charges."
      : "",
  };

  if (!progress.willRetry) {
    const guidance = remaining > 0 && progress.status !== 0
      ? `No further automatic retries for this turn. Retry after ${retryTime}, once this turn finishes.`
      : "No further automatic retries for this turn. You can submit a new request when this turn finishes.";
    return {
      ...common,
      phase: "stopped",
      title: `${progress.service}: automatic retry stopped`,
      heading: "Automatic retry has stopped",
      detail: `${explanation} ${guidance}`,
      guidance,
      badge: progress.status ? common.badge : "Stopped",
      remaining: progress.status === 0 ? null : remaining,
      countdownLabel: "Wait before a new request",
      sidebarLabel: "Stopped",
    };
  }
  if (progress.status === 0) {
    const guidance = "The request is still running. No retry countdown has been supplied; you do not need to resend.";
    return {
      ...common,
      phase: "slow",
      title: `${progress.service}: waiting for a response`,
      heading: "Still waiting on the service",
      detail: `${explanation} ${guidance}`,
      guidance,
      remaining: null,
      sidebarLabel: "Waiting",
    };
  }
  if (remaining === 0) {
    const guidance = "The retry deadline has passed. Waiting for the server's actual result; this is not a success signal. You do not need to resend.";
    return {
      ...common,
      phase: "retry-wait",
      title: `${progress.service}: waiting for the retry response`,
      heading: "Waiting for the retry response",
      detail: `${explanation} ${guidance}`,
      guidance,
      countdownLabel: "Cooldown elapsed",
      sidebarLabel: "Waiting",
    };
  }
  const guidance = `Waiting until ${retryTime}, then retrying automatically. You do not need to resend.`;
  const duration = progress.deadline - progress.startedAt;
  return {
    ...common,
    phase: "cooldown",
    title: `${progress.service}: retry in ${remaining}s`,
    heading: progress.status === 429
      ? billing ? "Azure's billing API is catching its breath" : "Giving the service a little breathing room"
      : "Giving the service a moment to recover",
    detail: `${explanation} ${guidance}`,
    guidance,
    countdownLabel: "Until the retry window",
    sidebarLabel: `${remaining}s`,
    percent: duration > 0 ? Math.min(99, Math.max(0, Math.floor((now - progress.startedAt) / duration * 100))) : 0,
  };
}

export function toolHttpStatus(result) {
  if (typeof result !== "string") return null;
  const status = /^HTTP\s+(\d{3})\b/.exec(result);
  return status ? Number(status[1]) : null;
}

export function toolResultSucceeded(sdkSuccess, result) {
  const status = toolHttpStatus(result);
  if (sdkSuccess === false || status >= 400) return false;
  return !(typeof result === "string" && /^\s*Error:/i.test(result));
}

const coverageLabels = {
  complete: "",
  partial: "Partial",
  access_required: "Access required",
  pending: "Pending",
  cached: "Cached",
  not_fresh: "Not fresh",
  recovered: "Recovered after retry",
  absent: "Confirmed absent",
  throttled: "Throttled (HTTP 429)",
  failed: "Failed",
};

// Live events and replay carry the same host classification. Older servers sent only SDK success and text.
export function toolCoverage({ coverage, success, result }) {
  if (coverage && Object.hasOwn(coverageLabels, coverage.state)) return coverage;
  if (success == null && result == null) return { state: "pending" };
  const status = toolHttpStatus(result);
  if (status === 429) return { state: "throttled" };
  if (status === 401 && result.includes('"consent_required"')) return { state: "access_required" };
  if (!toolResultSucceeded(success, result)) return { state: "failed" };
  if (status === 202) return { state: "pending" };
  const batch = /^PARTIAL RESULT: (\d+) of (\d+) requests failed/.exec(result);
  if (batch) return { state: "partial", unavailable: Number(batch[1]), total: Number(batch[2]) };
  if (/PARTIAL RESULT|"complete"\s*:\s*false|"partial"\s*:\s*true/.test(result))
    return { state: "partial" };
  if (/"cacheStatus"\s*:\s*"(?:cached|stale_during_cooldown)"/.test(result))
    return { state: "cached" };
  return { state: "complete" };
}

export function coverageLabel(coverage) {
  const { state, unavailable, total } = coverage;
  if (state === "partial" && unavailable > 0 && total >= unavailable)
    return `Partial · ${unavailable} of ${total} sources unavailable`;
  return coverageLabels[state];
}

export function summarizeCoverage(calls) {
  const labels = new Set();
  let failed = 0;
  for (const call of calls) {
    if (!call.done) continue;
    const { coverage } = call;
    if (coverage.state === "failed" || coverage.state === "throttled") failed++;
    if (!["complete", "failed", "absent"].includes(coverage.state))
      labels.add(coverageLabel(coverage));
  }
  return { failed, coverage: [...labels].join(" · ") };
}
