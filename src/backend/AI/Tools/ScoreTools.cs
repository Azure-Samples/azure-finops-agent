using System.ComponentModel;
using System.Text.Json;
using AzureFinOps.Dashboard.Auth;
using Microsoft.Extensions.AI;

namespace AzureFinOps.Dashboard.AI.Tools;

public sealed class ScoreTools
{
    private const int MaxHistoryEntries = 100;
    private static readonly Dictionary<string, string[]> Dimensions = new(StringComparer.Ordinal)
    {
        ["crawl"] = ["budgets", "tagging", "exports", "alerts", "policy", "waste", "visibility"],
        ["walk"] = ["commitments", "rightsizing", "devtest", "tagpolicy", "ahub", "storageopt"],
        ["run"] = ["execreporting", "chargeback", "uniteconomics", "anomaly", "allocation", "aicost"],
        ["playbook"] = ["budgets", "alerts", "anomaly", "egress", "reservations", "tagging"],
    };
    private static readonly string AgentHome =
        Environment.GetEnvironmentVariable("AGENT_HOME") ?? Environment.GetEnvironmentVariable("COPILOT_HOME")
        ?? Path.Combine(Path.GetTempPath(), "azure-finops-agent");
    private static readonly Lock _fileLock = new();
    private static int _legacyHistoryChecked;

    private readonly UserTokens _tokens;

    public ScoreTools(UserTokens tokens)
    {
        _tokens = tokens;
        DeleteLegacySharedHistory();
    }

    private string ScoreFile => Path.Combine(AgentHome, "scores", $"{_tokens.UserId}.json");

    public IEnumerable<AIFunction> Create()
    {
        yield return AIFunctionFactory.Create(ReportMaturityScore);
        yield return AIFunctionFactory.Create(GetScoreHistory);
    }

    [Description(@"Report FinOps maturity scores after evaluating a level (crawl, walk, run, or playbook). Call AFTER querying APIs and computing scores: submit once, in a later response than every evidence read it scores, never alongside QueryAzure calls, then answer with no further tool call. Make the required reads before submitting, but always submit: one dimension left open never withholds the card for the rest. Each dimension must include status=observed|unknown|notApplicable and evidenceCoverage=complete|partial|none. Only evidenceCoverage=complete may have status=observed and a 0-5 score. Partial or no evidence uses status=unknown and score=null, and its detail names what was not checked. Unknown is only for evidence that could not be read (a denied, failed or throttled read) or did not fit this turn's calls, never a shortcut past a read you can still make, such as a custom policy set's members; missing permission is unknown, not zero. A dimension with all its required reads is observed and never unknown because more could have been read. When one line of a multi-url read fails, correct it once if its error says how; a denied line needs no second try. A dimension needs every connected subscription's own line: one that stays unread makes it unknown (partial), whatever the others returned. When only a further scope stays unread (a resource group, management group or billing account), the dimension is observed with evidenceCoverage=complete if the lines that succeeded found what it scores, and its detail names that scope; if they found nothing it is unknown, never 0. An absent workload makes workload-specific controls notApplicable. Auto-saved to history for trend analysis.

Evaluate ALL the dimensions for the requested level via QueryAzure (ARM, and Microsoft Graph or Log Analytics URLs where relevant) and score each 0-5 with a `detail` of at most 20 words. Don't ask which to score — score them all. Plan the whole level first: fetch all its independent evidence in one response, putting same-kind GETs (every built-in policy definition, every budget scope) as url lines of one QueryAzure call and the rest as parallel calls, each with query that returns only the counts and amounts the dimension scores, and compute each response's figures inside its own query (one object holding every count and amount needed from that response); a level should need about 15 tool calls, not 30. Read each source once: before its first read, list every field any dimension, the savings ranking or the answer table needs from that response and select all of them in that one query (Advisor: impact, category, problem, solution, annual savings, currency, term and lastUpdated; budgets: amount, time grain, current spend and every notification's enabled flag, threshold and thresholdType; policyStates summarize: every assignment's definitions, effects and non-compliant counts; custom policy definition lists: every definition's displayName, policyType and effect, not a keyword-filtered subset). Another read of the same URL with a different query is a wasted call that pushes the level past the turn's tool-call budget; repeat a URL only to correct a query that returned an error. Figures an evidence query returned are final: never retype them into a query-only call. Make one short query-only call only when a cited figure combines numbers from different responses (a share of one response's total in another's), passing only those inputs; when no cited figure does, make none. When the user also asks for savings opportunities, rank them from the level's evidence (Advisor cost recommendations, waste counts, the month-to-date breakdown): no per-resource, daily, service-filtered or verification reads and no RecordSavingsAction.

DATA SCOPING: use filtered source aggregates for the requested level and subscription scope, not raw resource lists. Submit all dimensions of that level with concise evidence; do not drop unknown or low-scoring dimensions to reduce payload.

EVIDENCE IS MANDATORY: each observed `detail` cites concrete counts, %, cost or other measured evidence. Unknown/notApplicable dimensions give a reason without invented numbers. Note per-subscription differences briefly (for example '2 of 3 subscriptions') instead of treating a sample as the whole estate; the score card shows each detail, so keep it to the decisive figures, not a narrative.

CRAWL — Visibility & Baseline (id slug — label — what to check):
  1. budgets — 'Budgets & thresholds' — Cost Mgmt budgets (GET {scope}/providers/Microsoft.CostManagement/budgets for each subscription and, when they all fit one call of 50 url lines, each resource group, as url lines of that call): count, amounts, notification config. With more resource groups than that, read only the subscriptions' own budgets, and the detail says resource-group budgets were not checked; when a resource group's line fails (a managed resource group can deny it), the detail names that group. The dimension is unknown (partial), not 0, when a subscription's own list is unread, or when a resource group is unread and no budget was found anywhere. Flag unrealistic (≥$1M placeholders) and missing alerts.
  2. tagging — 'Tagging for accountability' — Resource Graph: total resources + % carrying CostCenter, Owner, Environment (exact key names), plus the same keys in any casing (key lookup in tags is case-sensitive, so also count countif(tostring(bag_keys(tags)) contains '""costcenter""'), which matches the whole key case-insensitively), so a key present only in other casing is reported as inconsistent casing, not absent. Flag inconsistent casing ('department' vs 'Department') and placeholder values ('unassigned', 'unknown').
  3. exports — 'Cost data exports' — list Cost Mgmt exports at the subscription (GET /subscriptions/{id}/providers/Microsoft.CostManagement/exports) and, as url lines of the same call, at higher scopes known from the connection context whose central export also feeds this subscription's ingestion: its management groups only when the subscriptions are Enterprise Agreement (quotaId EnterpriseAgreement_2014-09-01; management-group exports exist for no other agreement, and hold usage only) via /providers/Microsoft.Management/managementGroups/{id}/providers/Microsoft.CostManagement/exports, and billing accounts via /providers/Microsoft.Billing/billingAccounts/{id}/providers/Microsoft.CostManagement/exports. Score 0 only when every one of these lists was read and is empty; the detail names which scopes were checked. A higher scope that fails for this user is unknown, not an empty result: a central export may exist there, so with no export found at another scope the dimension is unknown (partial), and with one found it is scored and the detail names the unread scope. An error saying that the agreement does not support management-group exports (a Microsoft Customer Agreement subscription can carry Enterprise Agreement's quotaId) shows that none exist there. A billing account the connection context does not name cannot be listed: the detail says billing-account exports were not checked, and the dimension is scored from the others.
  4. alerts — 'Cost alerts & scheduled actions' — list GET /subscriptions/{id}/providers/Microsoft.CostManagement/scheduledActions; cost anomaly alerts are scheduled actions of kind InsightAlert, so that one list covers both, and the detail states that it includes anomaly alerts (kind InsightAlert). An enabled budget notification (read for the budgets dimension) is also a cost alert: score 0 only when scheduledActions is empty AND no budget has an enabled notification; when scheduledActions is empty but a budget notification is enabled, score from that instead and say so in the detail. A resource group whose budgets could not be read matters here only when no alert and no enabled notification was found: then the dimension is unknown. The budgets, exports and scheduledActions URLs above, and the policy, policyStates summarize and Advisor paths in the system prompt, are verified: call them directly, without api-version (the host adds it), with no provider, documentation or spec lookup first.
  5. policy — 'Governance guardrails' — policy assignments visible at the connected subscription scope (atScope() includes inherited management-group assignments) enforcing FinOps tagging or cost controls: get every assigned policyDefinitionId's displayName and effect in one response: GET built-in IDs (/providers/Microsoft.Authorization/...) directly as url lines of one call, but read custom definitions from the subscription-scope lists /subscriptions/{id}/providers/Microsoft.Authorization/policySetDefinitions and policyDefinitions with $filter=policyType eq 'Custom', which include definitions stored at containing management groups that a subscription-scoped identity cannot GET directly (403) (Resource Graph PolicyResources holds no built-in definitions), take compliance from policyStates summarize, and score from those definitions, never from assignment names. A built-in initiative (policy set) is classified by its own displayName (a security or regulatory benchmark is not a FinOps cost or tagging control), so its member definitions need no read. A custom initiative cannot be classified by a generic set name: read that assigned set definition's properties.policyDefinitions member policyDefinitionIds, then resolve each member's displayName and policyRule.then.effect from the returned custom definition lists or, for a built-in member, one GET of the exact definition id. Do not call the dimension complete, and do not score 0, until every member needed to classify each assigned custom initiative is resolved; an absent member because the set has no cost/tag control is evidence only after that complete member read. A definition whose exact id, as the assignment or set names it, returns 404 PolicyDefinitionNotFound or PolicySetDefinitionNotFound is resolved: Azure holds no such definition, so the detail counts it as missing and the dimension is scored from the others.
  6. waste — 'Waste identification & cleanup' — counts of unattached disks, orphaned public IPs, empty App Service plans, empty resource groups (groups with no resource: ResourceContainers resource groups leftouter-joined to a Resources count by subscriptionId and tolower(resourceGroup), never inferred from provisioningState).
  7. visibility — 'Cost visibility & ownership' — MTD spend grouped by RG and by top services.

WALK — Optimization & Governance (id slug — label — what to check):
  1. commitments — 'Reservations & Savings Plans' — RI/SP coverage % and utilization; Advisor RI/SP recommendations + their $ savings. Score 0 if no commitments and recommendations are being ignored.
  2. rightsizing — 'Right-sizing' — Advisor cost right-sizing/SKU recommendations: count + estimated $ savings; underutilized VMs/disks.
  3. devtest — 'Dev/Test scheduling' — auto-shutdown / start-stop schedules on non-prod VMs; count of non-prod VMs running 24x7 with no schedule.
  4. tagpolicy — 'Tag policy enforcement' — Azure Policy assignments that require/append/deny on tags (effects: Require, Modify, Deny) and their compliance % (both from policyStates summarize at the connected scope).
  5. ahub — 'Hybrid Benefit & licensing' — Windows/SQL Azure Hybrid Benefit applied vs eligible; SQL license type; reserved capacity for licensing.
  6. storageopt — 'Storage & lifecycle optimization' — blob lifecycle management policies, access-tier distribution (Hot/Cool/Archive), stale snapshots, premium disks on deallocated VMs.

RUN — Scale & Accountability (id slug — label — what to check):
  1. execreporting — 'Executive reporting & forecasting' — Cost Mgmt views, scheduled exports feeding BI, forecast usage, budget/anomaly trendlines for leadership.
  2. chargeback — 'Chargeback / showback readiness' — % of spend attributable to a cost owner via CostCenter/Owner tags or subscription/MG mapping; cost allocation rules configured.
  3. uniteconomics — 'Unit economics' — feasibility of cost-per-unit metrics (cost/customer, cost/transaction) from tags + meters; presence of business dimensions on resources.
  4. anomaly — 'Anomaly detection' — cost anomaly alerts at subscription/resource scope: count + routing/recipients. Score 0 if none.
  5. allocation — 'Cost allocation & MG governance' — management-group hierarchy depth, policy at MG scope, subscription-to-team mapping, Cost Mgmt cost-allocation rules.
  6. aicost — 'AI / GPU & emerging cost' — Azure OpenAI/Foundry spend and PTU vs PAYG mix in detail. Check GPU spend in parallel: filter AmortizedCost usage to MeterCategory Virtual Machines, group by Meter and PricingModel across the same period and scopes (VMs, scale sets and AKS nodes). Identify GPU meters by VM family (NC, ND, NG, NV); today's inventory cannot establish past spend. Flag uncommitted GPU/AI spend only where pricing confirms it. Supply gpuCost as the GPU sums by currency from query (e.g. {""EUR"":12.50}), or ""noCharges"" only when the complete meter check found no GPU rows, not when charges net to zero. Use gpuCost=null if the GPU check lacks a scope, page or meter classification. Keep a complete GPU finding even if the AI check failed; the card appends it to detail. If either check is incomplete use status=unknown, score=null and name the gap. Only confirmed absence of both workloads is notApplicable. Carbon optional.

PLAYBOOK — budgets (subscription coverage), alerts (actual and forecast thresholds), anomaly (anomaly alerts), egress (bandwidth share of total cost), reservations (utilization), tagging (cost grouped by application or team).

Return every dimension exactly once: id=slug, label=exact name above, status=observed|unknown|notApplicable, evidenceCoverage=complete|partial|none, score=0-5 for observed or null otherwise, detail=at most 20 words of decisive evidence (counts, %, amounts) or the specific reason evidence is unavailable.")]
    private string ReportMaturityScore(
        [Description("Level: 'crawl', 'walk', 'run', or 'playbook'")] string level,
        [Description(@"Native JSON array (not an escaped string) of all requested level dimensions with concise filtered evidence (each detail at most 20 words), not raw resource lists. Example: [{""id"":""tagging"",""label"":""Tagging"",""status"":""observed"",""evidenceCoverage"":""complete"",""score"":3,""detail"":""45% of resources tagged""}]. For aicost also include gpuCost (amount per ISO currency, ""noCharges"" or null). Partial/no evidence uses status=unknown, score=null and a reason; never score a partial check as observed.")] JsonElement? scores = null)
    {
        if (!Dimensions.TryGetValue(level, out var required)) return "Error: invalid maturity level.";
        var normalized = NormalizeScores(ModelJson.Text(scores), required);
        if (normalized is null)
            return $"Error: unfinished {level} assessment. Submit exactly these IDs once each: {string.Join(", ", required)}. Include label, detail, status, evidenceCoverage and an observed 0-5 score only for complete evidence, or null for unknown/notApplicable. No score was saved.";
        var reported = Infrastructure.ToolExecutionContext.Current?.ReportedLevels;
        if (reported?.TryAdd(level, 0) == false) return $"Error: the {level} score was already submitted this turn.";
        if (!SaveScore(level, normalized))
        {
            reported?.TryRemove(level, out _);
            return "Error: the score could not be saved. The assessment is unfinished.";
        }
        return $"__MATURITY_SCORE__:{level}:{normalized}";
    }

    internal static string? NormalizeScores(string scores, string[]? required = null)
    {
        try
        {
            using var document = ModelJson.TryParse(scores, JsonValueKind.Array);
            if (document is null || document.RootElement.GetArrayLength() is < 1 or > 30) return null;
            var normalized = new List<object>();
            var identifiers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString();
                var label = item.GetProperty("label").GetString();
                var detail = item.GetProperty("detail").GetString();
                var status = item.GetProperty("status").GetString();
                var evidenceCoverage = item.GetProperty("evidenceCoverage").GetString();
                if (string.IsNullOrWhiteSpace(id) || !identifiers.Add(id) || string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(detail)) return null;
                if (evidenceCoverage is not ("complete" or "partial" or "none")) return null;
                int? score = null;
                if (status == "observed")
                {
                    if (evidenceCoverage != "complete") return null;
                    if (!item.GetProperty("score").TryGetInt32(out var value) || value is < 0 or > 5) return null;
                    score = value;
                }
                else if (status is not ("unknown" or "notApplicable") || status == "unknown" && evidenceCoverage == "complete"
                    || item.TryGetProperty("score", out var unscored) && unscored.ValueKind != JsonValueKind.Null) return null;
                if (id == "aicost")
                {
                    // A complete GPU read can accompany a failed AI read in a partial dimension.
                    var gpu = evidenceCoverage == "none" ? null : GpuFinding(item, status == "notApplicable");
                    if (gpu is null || evidenceCoverage != "complete")
                    {
                        score = null;
                        status = "unknown";
                        if (evidenceCoverage == "complete") evidenceCoverage = "partial";
                    }
                    detail += $"; GPU: {gpu ?? "unknown"}";
                }
                normalized.Add(new { id, label, score, detail, status, evidenceCoverage });
            }
            if (required is not null && !identifiers.SetEquals(required)) return null;
            return JsonSerializer.Serialize(normalized);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static string? GpuFinding(JsonElement item, bool requireAbsence)
    {
        if (!item.TryGetProperty("gpuCost", out var cost)) return null;
        if (cost.ValueKind == JsonValueKind.String && cost.GetString() == "noCharges") return "no charges returned";
        if (requireAbsence || cost.ValueKind != JsonValueKind.Object) return null;
        var amounts = new Dictionary<string, decimal>();
        foreach (var entry in cost.EnumerateObject())
        {
            if (entry.Name.Length != 3 || !entry.Name.All(char.IsAsciiLetterUpper)
                || entry.Value.ValueKind != JsonValueKind.Number || !entry.Value.TryGetDecimal(out var amount)
                || !amounts.TryAdd(entry.Name, amount)) return null;
        }
        return amounts.Count == 0 ? null : string.Join(", ", amounts.Select(pair => FormattableString.Invariant($"{pair.Key} {pair.Value}")));
    }

    private bool SaveScore(string level, string scores)
    {
        try
        {
            var entry = new ScoreHistoryEntry
            {
                Timestamp = DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                Level = level.ToLowerInvariant(),
                Scores = scores
            };

            lock (_fileLock)
            {
                var history = LoadHistory();
                history.Add(entry);
                if (history.Count > MaxHistoryEntries)
                    history = history[^MaxHistoryEntries..];
                Directory.CreateDirectory(Path.GetDirectoryName(ScoreFile)!);
                File.WriteAllText(ScoreFile, JsonSerializer.Serialize(history));
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Infrastructure.HttpHelper.Logger?.LogError("Maturity score persistence failed: {ErrorType}", error.GetType().Name);
            return false;
        }
    }

    [Description(@"Retrieve the owner's stored maturity history for trends. Pass the requested level filter instead of loading all levels; omit only for an explicit cross-level overview. The host filters at most 100 retained assessments, not live Azure resources. Reuse one response for the comparison rather than fetching per date. No date-range or arbitrary row-limit parameter is supported, and retained history is not an unlimited audit trail.")]
    private string GetScoreHistory(
        [Description("Filter by the requested level: crawl, walk, run or playbook. Omit only for cross-level history; repeated calls for individual dates are unnecessary.")] string? level = null)
    {
        List<ScoreHistoryEntry> history;
        lock (_fileLock)
        {
            history = LoadHistory();
        }

        if (!string.IsNullOrWhiteSpace(level))
            history = history.Where(h => h.Level.Equals(level.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        if (history.Count == 0)
            return "No score history found. Run a maturity scoring first to establish a baseline.";

        return JsonSerializer.Serialize(history);
    }

    private List<ScoreHistoryEntry> LoadHistory()
    {
        try
        {
            if (File.Exists(ScoreFile))
            {
                var json = File.ReadAllText(ScoreFile);
                return JsonSerializer.Deserialize<List<ScoreHistoryEntry>>(json) ?? [];
            }
        }
        catch { }
        return [];
    }

    private static void DeleteLegacySharedHistory()
    {
        if (Interlocked.Exchange(ref _legacyHistoryChecked, 1) != 0) return;

        try
        {
            var legacyRoot = Environment.GetEnvironmentVariable("HOME") ?? Path.GetTempPath();
            var legacyFile = Path.Combine(legacyRoot, "finops-agent-scores", "score-history.json");
            if (File.Exists(legacyFile)) File.Delete(legacyFile);
        }
        catch
        {
            // The legacy file is never read. A failed cleanup cannot expose it
            // through this tool, so score reporting should remain available.
        }
    }

    private class ScoreHistoryEntry
    {
        public string Timestamp { get; set; } = "";
        public string Level { get; set; } = "";
        public string Scores { get; set; } = "";
    }
}
