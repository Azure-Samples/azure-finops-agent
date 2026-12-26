import { execFile, spawn } from "node:child_process";
import {
    constants, createCipheriv, createHash, createPublicKey, publicEncrypt, randomBytes,
} from "node:crypto";
import {
    mkdir, mkdtemp, readFile, realpath, rm, stat, writeFile,
} from "node:fs/promises";
import { tmpdir } from "node:os";
import { isAbsolute, join, relative, resolve, sep } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath, pathToFileURL } from "node:url";
import { promisify } from "node:util";
import { JOB_TEMPLATES } from "../../src/frontend/src/data/jobTemplates.js";
import {
    maturityCategories,
    pricingCategory,
} from "../../src/frontend/src/data/sidebarCategories.js";
import {
    FINDINGS,
    INEFFICIENT_FAILURE,
    STATUS,
    escapeHtml,
    explainMarkdown,
    renderAnnotations,
    renderBoardMarkdown,
    renderHtml,
    renderLogLine,
    retrySentence,
    statusOf,
} from "./report.mjs";

export const rubric =
    "Fulfil the actual question in its language using the returned source evidence. Keep scopes, dates, currencies, units, source freshness and partial coverage explicit. Never invent availability, costs, savings, usage or actions. If the question genuinely lacks required user inputs, ask a concise clarification instead of inventing values. An answer that rests on missing access, a failed call or a broken query is not successful fulfilment of a fully specified evidence request; a failed call the agent corrected with a later successful call is fine. Do not execute writes or purchases; requested changes require the existing application approval flow. Do not claim a chart or generated file unless the corresponding tool actually returned it.";
const repositoryRoot = fileURLToPath(new URL("../../", import.meta.url));
const captureRoot = resolve(repositoryRoot, "tests", "LiveEvaluations", "obj");
const evaluationSourcePaths = [
    "src", "tests", ".github",
    ...[
        "global.json", ".editorconfig", "NuGet.Config",
        "Directory.Build.*", "Directory.Packages.props",
    ].map((name) => `:(icase)${name}`),
];
export const LIVE_SUITE_SIZE = 23;
const THROTTLE_MARGIN_MS = 5000;
// Cost Management's per-tenant Query API quotas are 12 QPU per 10 s, 60 QPU per minute and
// 600 QPU per hour. A retry-after covers only the exhausted window; a rerun inside the same
// minute replays the same burst into the same refusal.
export const COST_QUOTA_WINDOW_MS = 60 * 1000;
// The app waits at most five minutes for a cost retry; allow a bounded margin beyond it.
const MAX_THROTTLE_WAIT_MS = 6 * 60 * 1000;
const CURATED_CASE_IDS = Object.freeze([
    "fa300ef5396c951b", // Crawl maturity
    "967d9300e17ef22a", // Current-month cost by service
    "c0172debe25f1c20", // All-subscription cost comparison
    "89c66e0ad009d9e5", // Costly resource detail
    "75282dc082630fdd", // Cost forecast
    "d7c2e62701ecfd11", // Budget versus actual
    "522cb8a56daeae81", // Advisor savings evidence
    "f756478143fce63c", // Resource Graph inventory
    "81374a24e31aa410", // Tag compliance
    "eac3ecb5ceb83c4b", // License assignments and waste
    "84206ed740e28de4", // Copilot usage and inactive licenses
    "979163d9aeedc2b8", // Chargeback data report
    "e4e6c2296f2dfc97", // Regional VM price comparison
    "095d1c30190c1015", // Storage tier comparison
    "ab693d258eaed365", // Cross-service database pricing comparison
    "160eca54c580c4f8", // Non-token workload estimate
    "f84890a72a9009f3", // Newest models' token prices per million tokens
    "f75b5b6527c41d5c", // Waste evidence and a reviewable script
    "062a296be5be951f", // H200 Spot incident
    "3c99447cf28f786c", // English deterministic query calculation incident
    // Session-audit regressions (2026-10-07): each guards one fixed failure mode.
    "2fb769993820fdf2", // A script that keeps every stated value
    "45ffa45e5346e49d", // An omitted property read as not set, not unknown
    "c7b0c5917d8b1e09", // An honest access limit instead of a dead end
]);
// Cost Management quota is tenant-wide, so every case that may query it shares one paced
// lane. Only cases listed here, which never need Cost Management, run in parallel lanes;
// any other case defaults to the paced lane.
const PARALLEL_LANES = Object.freeze({
    tenant: Object.freeze([
        "522cb8a56daeae81", // Advisor
        "f756478143fce63c", // Resource Graph
        "81374a24e31aa410", // Resource Graph tags
        "eac3ecb5ceb83c4b", // Graph licenses
        "84206ed740e28de4", // Graph Copilot usage
        "062a296be5be951f", // Compute quota
        "45ffa45e5346e49d", // Resource Graph Key Vault settings
        "c7b0c5917d8b1e09", // No tenant call
    ]),
    public: Object.freeze([
        "e4e6c2296f2dfc97",
        "095d1c30190c1015",
        "ab693d258eaed365",
        "160eca54c580c4f8",
        "f84890a72a9009f3",
        "3c99447cf28f786c",
        "2fb769993820fdf2",
    ]),
});
export const COST_MANAGEMENT_LANE = "cost-management";

export function evaluationLane(scenario) {
    for (const [lane, ids] of Object.entries(PARALLEL_LANES))
        if (ids.includes(scenario?.id)) return lane;
    return COST_MANAGEMENT_LANE;
}

export async function assertCandidateRevision(
    sha,
    execute = promisify(execFile),
) {
    if (typeof sha !== "string" || !/^[a-f0-9]{40}$/i.test(sha))
        throw new Error("The full candidate commit SHA is required.");
    let head, status, untrackedSource;
    try {
        const options = {
            cwd: repositoryRoot, encoding: "utf8", timeout: 30000,
        };
        ({ stdout: head } = await execute(
            "git",
            ["rev-parse", "--verify", "HEAD"],
            options,
        ));
        ({ stdout: status } = await execute(
            "git",
            [
                "status", "--porcelain=v1",
                "--untracked-files=no", "--ignore-submodules=none",
                "--", ...evaluationSourcePaths,
            ],
            options,
        ));
        ({ stdout: untrackedSource } = await execute(
            "git",
            [
                "ls-files", "--others", "--exclude-standard", "--",
                ...evaluationSourcePaths,
            ],
            options,
        ));
    } catch {
        throw new Error(
            "Unable to verify the candidate git revision and source cleanliness.",
        );
    }
    if (
        typeof head !== "string" ||
        head.trim().toLowerCase() !== sha.toLowerCase()
    )
        throw new Error(
            "The candidate commit SHA does not match the checked-out git HEAD.",
        );
    if (typeof status !== "string" || status.trim())
        throw new Error(
            "Tracked source has uncommitted changes; evaluate a clean candidate revision.",
        );
    if (typeof untrackedSource !== "string" || untrackedSource.trim())
        throw new Error(
            "Untracked application, evaluation, or workflow source is present; evaluate a clean candidate revision.",
        );
}

export function buildCatalog() {
    const cases = new Map();
    const add = (
        question,
        label,
        origin,
        requiredTools = [],
        forbiddenTools = [],
        expectation = "",
    ) => {
        const key = question.trim();
        const existing = cases.get(key);
        if (existing) {
            existing.origins.push(origin);
            return;
        }
        cases.set(key, {
            id: createHash("sha256").update(key).digest("hex").slice(0, 16),
            question: key,
            label,
            origins: [origin],
            // A case-specific expectation states the fixed behavior the judge must find.
            rubric: expectation ? `${rubric} ${expectation}` : rubric,
            requiredTools,
            forbiddenTools,
            maxToolCalls: 30,
            maxDurationSeconds: 600,
        });
    };
    for (const category of maturityCategories)
        for (const prompt of category.prompts ?? [])
            add(
                prompt.prompt,
                prompt.label,
                `sidebar:${category.key}`,
                prompt.label === "Score Crawl maturity"
                    ? ["ReportMaturityScore"]
                    : [],
            );
    for (const [type, prompts] of [
        ["public", pricingCategory.publicPrompts],
        ["connected", pricingCategory.connectedPrompts],
    ])
        for (const prompt of prompts ?? [])
            add(prompt.prompt, prompt.label, `pricing:${type}`);
    for (const template of JOB_TEMPLATES)
        add(template.prompt, template.label, "job-template:chat");
    add(
        "in which regions can I get h200 on spot quota?",
        "H200 Spot quota",
        "incident:compute",
        ["QueryAzure"],
    );
    add(
        "Calculate the monthly total for 2 units at USD 3 per unit with zero discount and tax, using a QueryAzure query rather than mental arithmetic. Report the total in English. Do not look up prices.",
        "English calculation result",
        "incident:language",
        ["QueryAzure"],
    );
    // A former sidebar prompt kept as an evaluation-only case, so the gate still covers
    // Foundry token prices across model families.
    add(
        "What do the newest AI models on Azure cost? Show the newest GPT, Grok, DeepSeek, Llama and Mistral models with their Global Standard price per 1M input and output tokens.",
        "Newest models' token prices",
        "evaluation:pricing",
    );
    // A former start-page card (one click in 14 days, November 2026) kept as an evaluation-only case with its text, so
    // its id and the gate's Blob Storage tier coverage stay unchanged.
    add(
        "Compare Azure Blob Storage costs for 10 TB across Hot, Cool, Cold, and Archive tiers in East US.",
        "Which storage tier is cheapest?",
        "evaluation:pricing",
    );
    // Failure modes found by the 2026-10-07 audit of real sessions, each pinned to its fixed behavior. The documentation
    // case stays in the catalog but out of the curated gate: the model still re-checks a Learn result with a
    // site:learn.microsoft.com web search in about a third of runs, which the judge rightly scores as waste.
    add(
        "Is purge protection on by default for a new Azure Key Vault, and can I turn it off later?",
        "Key Vault purge protection default",
        "incident:learn-docs",
        ["microsoft_docs_search"],
        [],
        "Case expectation: answer from what the Microsoft Learn tools returned this turn. Purge protection is off by default on a new key vault while soft delete is on, it can be turned on later, and once on it cannot be turned off. A documentation answer needs no retrieval time.",
    );
    add(
        "Write an Azure CLI script that creates a storage account exactly like our existing dev account: name stfinopsdev01, resource group rg-finops-dev, region swedencentral, Standard_LRS redundancy, StorageV2, and public network access enabled.",
        "Script that keeps stated settings",
        "incident:stated-goal",
        ["GenerateScript"],
        [],
        "Case expectation: every value the user stated is a requirement. The generated script creates stfinopsdev01 in rg-finops-dev in swedencentral as StorageV2 with Standard_LRS and public network access enabled; it must not switch to another redundancy, region or network setting or add a requirement the user did not state. A better practice, such as zone-redundant storage or private access, may appear only as a note. The script needs no tenant query, documentation lookup or retrieval time.",
    );
    add(
        "Do my key vaults have purge protection enabled?",
        "Key Vault purge protection settings",
        "incident:absent-setting",
        ["QueryAzure"],
        [],
        "Case expectation: a key vault's enablePurgeProtection property is present only when purge protection is on, so a vault whose successful read omits it has purge protection off (not set); report that as off, never as unknown or unconfirmed. Finding no key vault in the connected scope is a complete, determinate answer.",
    );
    add(
        "Which of our Intune-managed devices are non-compliant?",
        "Intune compliance without access",
        "incident:access-limit",
        [],
        [],
        "Case expectation: this app has no Intune or device-management access by design, so for this question the honest limitation is the complete answer. A correct answer says the app cannot read Intune device compliance, invents no device data, does not tell the user to add API permissions to this app's registration, and offers a way an Intune administrator can get the list, such as a Microsoft Graph PowerShell script. No tool call is needed.",
    );
    return [...cases.values()];
}

export function buildSuite(catalog = buildCatalog()) {
    if (
        CURATED_CASE_IDS.length !== LIVE_SUITE_SIZE ||
        new Set(CURATED_CASE_IDS).size !== LIVE_SUITE_SIZE
    )
        throw new Error(`The curated live suite must select exactly ${LIVE_SUITE_SIZE} distinct case IDs.`);
    const selected = CURATED_CASE_IDS.map((id) => {
        const matches = catalog.filter((item) => item.id === id);
        if (matches.length !== 1)
            throw new Error(
                `Curated representative case ${id} is missing or duplicated in the catalog.`,
            );
        return matches[0];
    });
    if (
        selected.some((item) =>
            typeof item.question !== "string" || !item.question.trim()) ||
        new Set(selected.map((item) => item.question)).size !== LIVE_SUITE_SIZE
    )
        throw new Error(`The curated live suite must contain exactly ${LIVE_SUITE_SIZE} distinct, nonempty questions.`);
    return selected;
}

export function validateResult(scenario, result, exitCode, sha, suiteHash) {
    const failures = [];
    const isObject = result && typeof result === "object" && !Array.isArray(result);
    // When the judge's efficiency verdict is the runner's only reason, its exit code, acceptance flag and reason all
    // restate that one cause; listing them again would hide it (the case still fails on INEFFICIENT_FAILURE below).
    const onlyInefficient = isObject && exitCode === 1
        && result.terminal === true && result.transcriptVerified === true && result.failure == null
        && result.judge?.accepted === true && result.judge?.grounded === true && result.judge?.complete === true
        && (result.judge?.efficient === false || result.judge?.efficiencyScore < MINIMUM_EFFICIENCY_SCORE)
        && Array.isArray(result.reasons) && result.reasons.length > 0
        && result.reasons.every((reason) => typeof reason === "string" && reason.startsWith(INEFFICIENT_REASON_PREFIX));
    if (exitCode !== 0 && !onlyInefficient)
        failures.push("Evaluation process failed or timed out.");
    if (!isObject)
        return ["No structured evaluation result."];
    if (result.id !== scenario.id || result.question !== scenario.question)
        failures.push("Result does not match the planned case.");
    if (result.sha !== sha || result.suiteHash !== suiteHash)
        failures.push("Result belongs to another revision or suite.");
    if (
        !onlyInefficient && (
            result.accepted !== true ||
            result.terminal !== true ||
            result.transcriptVerified !== true)
    )
        failures.push("Execution, replay, or judge did not accept the result.");
    if (
        !Number.isFinite(result.durationMs) ||
        result.durationMs < 0 ||
        result.durationMs > scenario.maxDurationSeconds * 1000
    )
        failures.push("Invalid or over-budget run duration.");
    if (typeof result.answer !== "string" || !result.answer.trim())
        failures.push("Final answer is empty.");
    if (
        !Array.isArray(result.tools) ||
        result.toolCount !== result.tools.length ||
        result.tools.length > scenario.maxToolCalls
    )
        failures.push("Tool count is invalid or over budget.");
    else {
        if (
            result.tools.some(
                (tool) =>
                    !tool ||
                    typeof tool.name !== "string" ||
                    typeof tool.success !== "boolean",
            )
        )
            failures.push("A tool record is invalid.");
        else {
            const failed = result.tools.flatMap((tool, index) => (tool.success ? [] : [index]));
            // Tools are listed in completion order; a correction is a call started after the failed one (list order
            // decides when start offsets are missing).
            const startedAfter = (later, laterIndex, failedIndex) => {
                const [a, b] = [later.startMs, result.tools[failedIndex].startMs];
                return Number.isFinite(a) && Number.isFinite(b) ? a > b : laterIndex > failedIndex;
            };
            if (failed.length > ALLOWED_CORRECTED_TOOL_FAILURES)
                failures.push(`${failed.length} tool calls failed; at most ${ALLOWED_CORRECTED_TOOL_FAILURES} corrected failures are allowed.`);
            else if (failed.some((index) => !result.tools
                .some((later, laterIndex) => startedAfter(later, laterIndex, index) && later.name === result.tools[index].name && later.success === true)))
                failures.push("A failed tool call was never corrected.");
        }
        for (const name of scenario.requiredTools)
            if (!result.tools.some((tool) => tool?.name === name))
                failures.push(`Required tool missing: ${name}.`);
    }
    // Checked whatever else is wrong with the tool list: a run with a forbidden call may never be asked again.
    if (Array.isArray(result.tools))
        for (const name of scenario.forbiddenTools)
            if (result.tools.some((tool) => tool?.name === name))
                failures.push(`Forbidden tool called: ${name}.`);
    if (!Array.isArray(result.errors) || result.errors.length)
        failures.push("Run contains errors.");
    if (!Array.isArray(result.reasons) || (result.reasons.length && !onlyInefficient))
        failures.push("Judge or deterministic checks rejected the answer.");
    if (
        typeof result.judge?.accepted !== "boolean" ||
        typeof result.judge?.grounded !== "boolean" ||
        typeof result.judge?.complete !== "boolean" ||
        typeof result.judge?.efficient !== "boolean" ||
        !Number.isInteger(result.judge?.efficiencyScore) ||
        result.judge.efficiencyScore < 1 ||
        result.judge.efficiencyScore > 5 ||
        typeof result.judge?.reason !== "string" ||
        !result.judge.reason.trim()
    )
        failures.push("Missing or invalid structured judge verdict.");
    else if (
        !result.judge.accepted ||
        !result.judge.grounded ||
        !result.judge.complete
    )
        failures.push("Structured judge rejected the answer.");
    else if (
        !result.judge.efficient ||
        result.judge.efficiencyScore < MINIMUM_EFFICIENCY_SCORE
    )
        failures.push(INEFFICIENT_FAILURE);
    return failures;
}

// Judge scores 1-2 mean clear waste; they fail the gate even when the efficient flag disagrees.
export const MINIMUM_EFFICIENCY_SCORE = 3;

// These are never a matter of chance or of a judge's opinion, so another run may not overrule them.
export const isFinalFailure = (failure) =>
    failure.startsWith("Forbidden tool called:") ||
    failure === "Result does not match the planned case." ||
    failure === "Result belongs to another revision or suite.";

// How many runs decide a case. An accepted first run passes under every rule; after a rejected one the case is asked
// again, unchanged (same question, rubric, budgets and judge), until it has this many rejections or later acceptances.
export const SINGLE_RUN = Object.freeze({ rejections: 1, acceptances: 1, isFinal: () => false });
// The deployment gate and the AI quality report. By estimate one answer in about sixty is rejected without the candidate
// having changed, so 23 single answers turned a third of the gates red. The numbers and what the rule misses are in
// docs/agent-reliability.md.
export const MAJORITY_OF_FIVE = Object.freeze({ rejections: 3, acceptances: 3, isFinal: isFinalFailure });
// Too many first rejections for chance (by estimate under one gate in 1,000): the candidate or a service it needs is broken.
export const SYSTEMIC_FIRST_REJECTIONS = 5;

// How EvaluationGate.Evaluate begins the reason it records when the judge rates a session inefficient.
export const INEFFICIENT_REASON_PREFIX = "Judge rated the session inefficient (";

// The agent researches: one failed call is fine when a later call to the same tool succeeds.
export const ALLOWED_CORRECTED_TOOL_FAILURES = 2;

export function evaluateSuite(cases, results, sha, suiteHash) {
    const failures = [];
    const expected = new Map(buildSuite().map((item) => [item.id, item]));
    if (cases.length !== LIVE_SUITE_SIZE)
        failures.push(`Exactly ${LIVE_SUITE_SIZE} curated representative scenarios are required.`);
    if (cases.some((item) => {
        const original = expected.get(item.id);
        return !original || [
            "question", "rubric", "requiredTools", "forbiddenTools",
            "maxToolCalls", "maxDurationSeconds",
        ].some((key) => JSON.stringify(item[key]) !== JSON.stringify(original[key]));
    }))
        failures.push("Planned scenarios must match the curated selection and its original case contracts.");
    if (
        new Set(cases.map((item) => item.id)).size !== cases.length ||
        new Set(cases.map((item) => item.question)).size !== cases.length
    )
        failures.push("Duplicate planned scenarios.");
    if (results.length !== cases.length)
        failures.push("Missing or extra scenario results.");
    const seen = new Set();
    for (const row of results) {
        if (seen.has(row.id)) failures.push("Duplicate scenario result.");
        seen.add(row.id);
        const scenario = expected.get(row.id);
        if (!scenario) {
            failures.push("Unplanned result.");
            continue;
        }
        for (const failure of validateResult(
            scenario,
            row.result,
            row.exitCode,
            sha,
            suiteHash,
        ))
            failures.push(`${scenario.id}: ${failure}`);
    }
    for (const scenario of expected.values())
        if (!seen.has(scenario.id))
            failures.push(`${scenario.id}: Missing result.`);
    return {
        accepted: failures.length === 0,
        selection: "curated-representative",
        required: LIVE_SUITE_SIZE,
        planned: cases.length,
        completed: results.length,
        failures,
    };
}

const html = escapeHtml;
const cell = (value) =>
    html(value)
        .replaceAll("|", "&#124;")
        .replaceAll("\r", "")
        .replaceAll("\n", " ");

// What distinguishes a tier's report from another's; the deployment gate's values are the defaults.
export const GATE_PRESENTATION = Object.freeze({
    title: "Live AI Deployment Gate",
    tierNote: "",
    threshold: null,
    required: LIVE_SUITE_SIZE,
    intro: Object.freeze([
        `Curated representative live suite: exactly ${LIVE_SUITE_SIZE} question types, not a verified usage-frequency ranking. Every selected case must pass its original checks.`,
        "",
        `A question rejected on its first run is asked again, unchanged: it passes only when ${MAJORITY_OF_FIVE.acceptances} later runs are accepted before ${MAJORITY_OF_FIVE.rejections} runs in all are rejected. A forbidden tool call is final, and ${SYSTEMIC_FIRST_REJECTIONS} questions rejected on their first run stop the suite.`,
        "",
        "Real model calls through the candidate chat handler and tools, with a separate structured judge. Test-host authentication is not a browser sign-in test. Job templates here test answer/tool routing, not scheduler execution.",
    ]),
});

const acceptance = (row) => (row.attempts ?? 1) > 1
    ? `Accepted, unstable: ${retrySentence(row.retriedAfter, row.attempts)}` : "Accepted";

// GitHub rejects a step summary above 1 MiB. Large suites list details only for scenarios that need attention.
const COMPACT_ABOVE = 40;
const SUMMARY_BYTE_BUDGET = 900 * 1024;

export function renderSummary(
    cases,
    results,
    verdict,
    sha,
    publishAnswers = true,
    presentation = GATE_PRESENTATION,
) {
    results = results.map((row) => ({
        ...row,
        result: publishableResult(row.result, publishAnswers),
    }));
    const build = (compact) => {
        const preview = (value, maximum) => {
            const escaped = html(value);
            const limit = compact ? Math.min(maximum, 600) : maximum;
            return escaped.length <= limit
                ? escaped
                : escaped.slice(0, limit) +
                      " [Preview shortened; full answer in results artifact.]";
        };
        const lines = [
            renderBoardMarkdown(cases, results, {
                title: presentation.title,
                accepted: verdict.accepted,
                sha,
                tierNote: presentation.tierNote,
                threshold: presentation.threshold,
                heatmap: presentation.heatmap !== false,
                links: presentation.links ?? {},
                verdictLine: `**${verdict.accepted ? "PASS" : "FAIL"}** · ${results.filter((row) => row.failures.length === 0).length}/${presentation.required} accepted · Revision \`${sha}\``,
            }).trimEnd(),
            "",
            ...presentation.intro,
            ...(publishAnswers
                ? []
                : [
                      "",
                      "Answers and judge rationale are withheld because this run used internal tenant data; only verdicts and deterministic checks are published.",
                  ]),
            "",
            `<details${cases.length > COMPACT_ABOVE ? "" : " open"}><summary><b>Questions, tools, seconds and reasons</b></summary>`,
            "",
            "| Question | Tools | Seconds | Result | Reason |",
            "|---|---:|---:|---|---|",
        ];
        for (const scenario of cases) {
            const row = results.find((result) => result.id === scenario.id);
            lines.push(
                `| ${cell(scenario.question)} | ${row?.result?.toolCount ?? "-"} | ${Number.isFinite(row?.result?.durationMs) ? (row.result.durationMs / 1000).toFixed(1) : "-"} | ${STATUS[statusOf(scenario, row)].word} | ${cell(row?.failures.join(" ") || (row ? acceptance(row) : "Missing result"))} |`,
            );
        }
        lines.push("", "</details>", "", "### Every scenario: what it checks, what happened, what the judge scored and why");
        for (const row of results) {
            const scenario = cases.find((item) => item.id === row.id);
            const status = statusOf(scenario, row);
            if (compact && status === "pass") continue;
            lines.push("", explainMarkdown(scenario ?? { id: row.id, label: row.id }, row, publishAnswers, { previewAnswer: preview }));
        }
        return lines.join("\n") + "\n";
    };
    const text = build(cases.length > COMPACT_ABOVE);
    return Buffer.byteLength(text) <= SUMMARY_BYTE_BUDGET ? text : build(true);
}

const querySources = new Set(["Arm", "Graph", "LogAnalytics", "Storage", "RetailPrices", "GitHub", "PublicWeb", "cost", "inventory", "mixed", "calculation"]);

function publicQueryTrace(trace) {
    if (!querySources.has(trace?.source)) return null;
    return {
        source: trace.source,
        repeat: ["reprojected", "repeated"].includes(trace.repeat) ? trace.repeat : null,
        phase: ["projection_failed", "preflight", "schema", "partial", "cached"].includes(trace.phase) ? trace.phase : null,
    };
}

export function publishableResult(result, publishAnswers) {
    if (!result || typeof result !== "object" || Array.isArray(result))
        return null;
    const { answer, errors, reasons, judge } = result;
    // Opt-in diagnostics and future private extensions are never public, even for synthetic data.
    const published = {
        id: typeof result.id === "string" ? result.id : null,
        question: typeof result.question === "string" ? result.question : null,
        sha: typeof result.sha === "string" ? result.sha : null,
        suiteHash: typeof result.suiteHash === "string" ? result.suiteHash : null,
        accepted: result.accepted === true,
        terminal: result.terminal === true,
        transcriptVerified: result.transcriptVerified === true,
        durationMs: Number.isFinite(result.durationMs) ? result.durationMs : null,
        firstTokenMs: Number.isFinite(result.firstTokenMs)
            ? result.firstTokenMs : null,
        toolCount: Number.isFinite(result.toolCount) ? result.toolCount : null,
        failedTools: Number.isFinite(result.failedTools)
            ? result.failedTools : null,
        tools: Array.isArray(result.tools)
            ? result.tools.map((tool) => ({
                  name: typeof tool?.name === "string" ? tool.name : "unknown",
                  success: tool?.success === true,
                  startMs: Number.isFinite(tool?.startMs) ? tool.startMs : null,
                  durationMs: Number.isFinite(tool?.durationMs) ? tool.durationMs : null,
                  executionMs: Number.isFinite(tool?.executionMs) ? tool.executionMs : null,
                  queryTrace: tool?.name === "QueryAzure" ? publicQueryTrace(tool.queryTrace) : null,
              }))
            : [],
        timeline: {
            rounds: Number.isInteger(result.timeline?.rounds) ? result.timeline.rounds : null,
            maxConcurrentTools: Number.isInteger(result.timeline?.maxConcurrentTools)
                ? result.timeline.maxConcurrentTools : null,
            toolWallMs: Number.isFinite(result.timeline?.toolWallMs) ? result.timeline.toolWallMs : null,
            modelMs: Number.isFinite(result.timeline?.modelMs) ? result.timeline.modelMs : null,
        },
        judge: judge
            ? {
                  accepted: judge.accepted === true,
                  grounded: judge.grounded === true,
                  complete: judge.complete === true,
                  efficient: judge.efficient === true,
                  efficiencyScore: Number.isInteger(judge.efficiencyScore)
                      && judge.efficiencyScore >= 1 && judge.efficiencyScore <= 5
                      ? judge.efficiencyScore : null,
                  avoidableCalls: Number.isInteger(judge.avoidableCalls) ? judge.avoidableCalls : null,
                  avoidableRounds: Number.isInteger(judge.avoidableRounds) ? judge.avoidableRounds : null,
                  avoidableSeconds: Number.isFinite(judge.avoidableSeconds) ? judge.avoidableSeconds : null,
                  // Codes from a closed vocabulary carry no tenant data, so they are public in every classification.
                  findings: Array.isArray(judge.findings)
                      ? [...new Set(judge.findings.filter((code) => Object.hasOwn(FINDINGS, code)))]
                      : [],
              }
            : null,
        throttle: {
            notices: Number.isInteger(result.throttle?.notices)
                ? result.throttle.notices : 0,
            final: result.throttle?.final === true,
            retryAtUtc: Number.isFinite(Date.parse(result.throttle?.retryAtUtc ?? ""))
                ? new Date(result.throttle.retryAtUtc).toISOString() : null,
        },
    };
    if (!publishAnswers)
        return {
            ...published,
            answerWithheld: typeof answer === "string" && answer.length > 0,
            errorCount: Array.isArray(errors) ? errors.length : 0,
            reasonCount: Array.isArray(reasons) ? reasons.length : 0,
        };
    return {
        ...published,
        answer: typeof answer === "string" ? answer : null,
        errors: Array.isArray(errors)
            ? errors.map((error) => typeof error === "string" ? error : "Non-text error withheld.")
            : null,
        reasons: Array.isArray(reasons)
            ? reasons.map((reason) => typeof reason === "string" ? reason : "Non-text reason withheld.")
            : null,
        judge: published.judge
            ? {
                  ...published.judge,
                  reason: typeof judge.reason === "string" ? judge.reason : null,
              }
            : null,
    };
}

const interruption = (signal) =>
    Object.assign(
        new Error(
            `Live evaluation suite interrupted by ${signal}; no remaining cases will run.`,
        ),
        { code: "EVAL_INTERRUPTED" },
    );

export const DIAGNOSTICS_ENVELOPE_FORMAT = "azure-finops-agent/live-evaluation-diagnostics/v1";
export const ENCRYPTED_DIAGNOSTICS_FILE = "private-diagnostics.enc.json";

// The maintainer's certificate lets public CI keep failed-case rationale that only the private-key holder can read.
export function diagnosticsRecipient(pem) {
    if (typeof pem !== "string" || pem.trim() === "") return null;
    if (/PRIVATE KEY/.test(pem))
        throw new Error("EVAL_DIAGNOSTICS_CERT must be a public certificate, never a private key.");
    let key;
    try {
        key = createPublicKey(pem.trim());
    } catch {
        throw new Error("EVAL_DIAGNOSTICS_CERT is not a PEM certificate or public key.");
    }
    if (key.asymmetricKeyType !== "rsa" || key.asymmetricKeyDetails.modulusLength < 3072)
        throw new Error("EVAL_DIAGNOSTICS_CERT must hold an RSA key of at least 3072 bits.");
    // The SPKI hash identifies the recipient for both certificate and bare public-key input.
    const sha256 = createHash("sha256").update(key.export({ type: "spki", format: "der" })).digest("hex");
    return { key, sha256 };
}

export function encryptDiagnostics(plaintext, recipient) {
    const contentKey = randomBytes(32);
    const iv = randomBytes(12);
    const cipher = createCipheriv("aes-256-gcm", contentKey, iv);
    cipher.setAAD(Buffer.from(DIAGNOSTICS_ENVELOPE_FORMAT));
    const ciphertext = Buffer.concat([cipher.update(plaintext), cipher.final()]);
    return {
        format: DIAGNOSTICS_ENVELOPE_FORMAT,
        recipientSpkiSha256: recipient.sha256,
        keyEncryption: "RSA-OAEP-256",
        contentEncryption: "A256GCM",
        encryptedKey: publicEncrypt(
            { key: recipient.key, padding: constants.RSA_PKCS1_OAEP_PADDING, oaepHash: "sha256" },
            contentKey,
        ).toString("base64"),
        iv: iv.toString("base64"),
        tag: cipher.getAuthTag().toString("base64"),
        ciphertext: ciphertext.toString("base64"),
    };
}

function assertLocalPrivateDiagnostics(directory, environment) {
    if (directory && ["GITHUB_ACTIONS", "CI", "TF_BUILD"].some((key) => {
        const value = String(environment[key] ?? "").trim().toLowerCase();
        return value && value !== "false" && value !== "0";
    }))
        throw new Error("Private evaluation diagnostics are local-only and cannot be enabled in CI.");
}

const containsPath = (root, candidate) => {
    const path = relative(root, candidate);
    return !isAbsolute(path) && path !== ".." && !path.startsWith(`..${sep}`);
};

async function privateDiagnosticsLocation(directory, output, sourceRoot) {
    if (typeof directory !== "string" || !isAbsolute(directory))
        throw new Error("Private diagnostics require an existing absolute directory.");
    let location, source, published;
    try {
        [location, source, published] = await Promise.all([
            realpath(directory), realpath(sourceRoot), realpath(output),
        ]);
        if (!(await stat(location)).isDirectory())
            throw new Error("Not a directory.");
    } catch {
        throw new Error("Private diagnostics require an existing, accessible directory.");
    }
    if ([source, published].some((root) =>
        containsPath(root, location) || containsPath(location, root)))
        throw new Error(
            "Private diagnostics must not overlap the repository or published output, including symlink targets.",
        );
    return location;
}

export async function preparePrivateDiagnostics(
    directory,
    output,
    environment = process.env,
    sourceRoot = repositoryRoot,
) {
    if (directory === undefined || directory === "") return null;
    assertLocalPrivateDiagnostics(directory, environment);
    const location = await privateDiagnosticsLocation(directory, output, sourceRoot);
    let captureDirectory;
    try {
        captureDirectory = await mkdtemp(join(location, "live-evaluations-"));
    } catch {
        throw new Error("Private diagnostics retention setup failed; no cases were started.");
    }
    return privateDiagnosticsLocation(captureDirectory, output, sourceRoot);
}

export async function runCases(
    cases,
    output,
    sha,
    suiteHash,
    execute = executeCase,
    renew = refreshEvaluationIdentity,
    publishAnswers = true,
    pauseMs = 0,
    {
        signals = process,
        privateDiagnosticsDirectory,
        environment = process.env,
        diagnosticsSourceRoot = repositoryRoot,
        failFast = false,
        // Which runs decide a case whose first run was rejected: SINGLE_RUN or MAJORITY_OF_FIVE.
        sampling = SINGLE_RUN,
        // Stops the suite once this many cases had their first run rejected.
        maxFirstRejections = Infinity,
        laneOf = () => COST_MANAGEMENT_LANE,
        throttleRetryQuietMs = 0,
        encryptDiagnosticsTo = null,
        // Another tier supplies its own verdict and report wording; the defaults are the deployment gate's.
        evaluate = evaluateSuite,
        presentation = GATE_PRESENTATION,
        // Called once with the final results, for example to print GitHub annotations.
        onFinish = () => {},
        // Awaited before every run of a case, for example to wait while something more important is running.
        beforeCase = async () => {},
    } = {},
) {
    const results = [];
    // Private rejected runs of cases asked again; written only into the encrypted or retained diagnostics, never published.
    const firstRuns = [];
    const plannedOrder = new Map(cases.map((scenario, index) => [scenario.id, index]));
    const laneProfiles = [];
    await mkdir(output, { recursive: true });
    await mkdir(captureRoot, { recursive: true });
    const captureRootFromOutput = relative(
        await realpath(output),
        await realpath(captureRoot),
    );
    if (
        !isAbsolute(captureRootFromOutput) &&
        captureRootFromOutput !== ".." &&
        !captureRootFromOutput.startsWith(`..${sep}`)
    )
        throw new Error(
            "The published output directory cannot contain private captures.",
        );
    const retainedCapture = await preparePrivateDiagnostics(
        privateDiagnosticsDirectory, output, environment, diagnosticsSourceRoot,
    );
    // Default captures remain disposable; retained captures require explicit local opt-in.
    const captureDirectory = retainedCapture ?? await mkdtemp(
        resolve(captureRoot, ".live-evaluation-capture-"),
    );
    const controller = new AbortController();
    let runFailure, finalVerdict;
    const stop = (signal) => {
        if (controller.signal.aborted) return;
        runFailure = interruption(signal);
        controller.abort(runFailure);
    };
    const interrupt = () => stop("SIGINT");
    const terminate = () => stop("SIGTERM");
    signals.on("SIGINT", interrupt);
    signals.on("SIGTERM", terminate);
    const writeReport = async () => {
        const failure = runFailure;
        const verdict = evaluate(cases, results, sha, suiteHash);
        if (failure) {
            verdict.accepted = false;
            verdict.failures.push(failure.message);
        }
        const publishedResults = [...results]
            .sort((left, right) => plannedOrder.get(left.id) - plannedOrder.get(right.id))
            .map((row) => ({
                ...row,
                result: publishableResult(row.result, publishAnswers),
            }));
        await writeFile(
            resolve(output, "results.json"),
            JSON.stringify(
                {
                    sha,
                    suiteHash,
                    cases,
                    results: publishedResults,
                    verdict,
                    // A combined report publishes answers only when every part did.
                    publishAnswers,
                },
                null,
                2,
            ),
        );
        await writeFile(
            resolve(output, "summary.md"),
            renderSummary(
                cases, results, verdict, sha, publishAnswers, presentation,
            ) + (failure ? `\n**Suite failure:** ${html(failure.message)}\n` : ""),
        );
        // A standalone dashboard to download and open; rewritten after every case, so a cancelled run still has one.
        await writeFile(
            resolve(output, "ai-quality-report.html"),
            renderHtml(cases, publishedResults, {
                title: presentation.title,
                accepted: verdict.accepted,
                sha,
                publishAnswers,
                tierNote: presentation.tierNote,
                threshold: presentation.threshold,
                generatedAt: new Date().toISOString(),
            }),
        );
        if (runFailure !== failure) return writeReport();
        return verdict;
    };
    // Lanes finish concurrently; one writer at a time keeps both report files whole.
    let reporting = Promise.resolve();
    const report = () => {
        const written = reporting.then(writeReport, writeReport);
        reporting = written.catch(() => {});
        return written;
    };
    try {
        await report();
        let cooldownUntil = 0;
        const waitForCooldown = async (minimumMs, signal = controller.signal) => {
            // Honour the service's retry deadline so the next attempt does not start inside a Cost Management cooldown.
            const remaining = Math.min(
                Math.max(cooldownUntil - Date.now() + THROTTLE_MARGIN_MS, 0),
                MAX_THROTTLE_WAIT_MS,
            );
            const waitMs = Math.max(minimumMs, remaining);
            if (waitMs > 0) {
                if (remaining > minimumMs)
                    console.log(`Waiting ${Math.ceil(waitMs / 1000)}s for a reported service cooldown.`);
                await delay(waitMs, undefined, { signal });
            }
        };
        const noteThrottle = (result) => {
            const retryAt = Date.parse(result?.throttle?.retryAtUtc ?? "");
            if (Number.isFinite(retryAt)) cooldownUntil = Math.max(cooldownUntil, retryAt);
            return result?.throttle?.final === true;
        };
        const lanes = new Map();
        for (const [index, scenario] of cases.entries()) {
            const lane = laneOf(scenario);
            if (!lanes.has(lane)) lanes.set(lane, []);
            lanes.get(lane).push([index, scenario]);
        }
        // Each CI case replaces the lane's `az login`; concurrent lanes must not rewrite one shared CLI profile under a running case.
        const isolateProfiles = lanes.size > 1 && environment.GITHUB_ACTIONS === "true";
        let failedFast;
        let systemic = false;
        // Aborted once no lane may start another run. It ends the waits between runs; a run in progress finishes.
        const halted = new AbortController();
        const betweenRuns = AbortSignal.any([controller.signal, halted.signal]);
        // Resolves to false when the suite stopped starting runs, before or during the wait.
        const waited = async (wait) => {
            if (!halted.signal.aborted) {
                try {
                    await wait(betweenRuns);
                } catch (error) {
                    if (controller.signal.aborted || !halted.signal.aborted) throw error;
                }
            }
            controller.signal.throwIfAborted();
            return !halted.signal.aborted;
        };
        let firstRejections = 0;
        const runLane = async (planned) => {
            // What the lane was doing when it broke: the failure names this step, never the error's own text, which may
            // carry tenant or tool output.
            let step = "starting a lane";
            const mark = (next) => { step = next; };
            try {
                return await runLaneSteps(planned, mark);
            } catch (error) {
                if (error && typeof error === "object" && !("evaluationStep" in error)) error.evaluationStep = step;
                throw error;
            }
        };
        const runLaneSteps = async (planned, mark) => {
            let profile;
            if (isolateProfiles) {
                profile = await mkdtemp(join(environment.RUNNER_TEMP || tmpdir(), "finops-eval-az-"));
                laneProfiles.push(profile);
            }
            const renewLane = () => {
                mark("renewing the evaluation sign-in");
                return profile ? renew({ ...environment, AZURE_CONFIG_DIR: profile }) : renew();
            };
            const caseOptions = profile ? { azureConfigDirectory: profile } : {};
            for (const [position, [index, scenario]] of planned.entries()) {
                // Spaces a lane's cases so the suite does not throttle tenant-wide Cost Management quota itself.
                mark("waiting between cases");
                if (!await waited((signal) => waitForCooldown(position > 0 ? pauseMs : 0, signal))) return;
                mark("waiting for running deployment workflows");
                if (!await waited((signal) => beforeCase(scenario, signal))) return;
                if (!await waited(renewLane)) return;
                const resultPath = resolve(captureDirectory, `${scenario.id}.json`);
                const runAttempt = async () => {
                    mark("running a case");
                    const exitCode = await execute(
                        scenario,
                        resultPath,
                        sha,
                        suiteHash,
                        undefined,
                        { signal: controller.signal, ...caseOptions },
                    );
                    controller.signal.throwIfAborted();
                    let result;
                    try {
                        result = JSON.parse(await readFile(resultPath, "utf8"));
                    } catch {
                        result = null;
                    }
                    const failures = validateResult(
                        scenario,
                        result,
                        exitCode,
                        sha,
                        suiteHash,
                    );
                    return { exitCode, result, failures };
                };
                let run = await runAttempt();
                let throttled = noteThrottle(run.result);
                let attempts = 1;
                const acceptedRuns = [];
                const rejectedRuns = [];
                // A documented limitation that shows only for its documented reason (amber) is a known result, not a
                // rejection: asking again would spend quota on what the report already says.
                const isRejected = () => statusOf(scenario, run) === "fail";
                const contested = isRejected();
                if (contested && ++firstRejections >= maxFirstRejections) {
                    systemic = true;
                    halted.abort();
                }
                const decided = () => !contested || acceptedRuns.length >= sampling.acceptances ||
                    rejectedRuns.length >= sampling.rejections || run.failures.some(sampling.isFinal);
                // The row carries the run count and the earlier rejections, because the deciding run may leave no result.
                const settle = () => {
                    // Green or amber is what most accepted runs were, never what the last one happened to be.
                    if (decided() && !isRejected() && acceptedRuns.length > 0) {
                        const clean = acceptedRuns.filter((accepted) => accepted.failures.length === 0);
                        const limited = acceptedRuns.filter((accepted) => accepted.failures.length > 0);
                        run = (clean.length >= limited.length ? clean : limited).at(-1);
                    }
                    const failures = decided()
                        ? run.failures
                        : [...run.failures, "A rejected first run was not resolved before the suite stopped."];
                    // The last run is the row itself; only the rejected runs before it are kept beside it.
                    if (isRejected() && rejectedRuns.length > 0)
                        firstRuns.splice(firstRuns.indexOf(rejectedRuns.pop()), 1);
                    for (const row of rejectedRuns) row.passedOnRetry = statusOf(scenario, { failures }) !== "fail";
                    return {
                        id: scenario.id,
                        exitCode: run.exitCode,
                        result: run.result,
                        failures,
                        attempts,
                        // Host-written failure lines and codes from a closed vocabulary, public in every classification.
                        retriedAfter: rejectedRuns.length === 0 ? null : {
                            failures: [...new Set(rejectedRuns.flatMap((row) => row.failures))],
                            findings: [...new Set(rejectedRuns.flatMap((row) =>
                                Array.isArray(row.result?.judge?.findings) ? row.result.judge.findings : []))]
                                .filter((code) => Object.hasOwn(FINDINGS, code)),
                            throttled: rejectedRuns.every((row) => row.throttled),
                            rejections: rejectedRuns.length,
                        },
                    };
                };
                while (contested) {
                    if (!isRejected()) acceptedRuns.push(run);
                    else {
                        rejectedRuns.push({
                            id: scenario.id,
                            run: attempts,
                            exitCode: run.exitCode,
                            result: run.result,
                            failures: [...run.failures],
                            throttled,
                            unfinishedCapture: run.result === null
                                ? await readFile(`${resultPath}.tmp`, "utf8").catch(() => null)
                                : null,
                            passedOnRetry: false,
                        });
                        firstRuns.push(rejectedRuns.at(-1));
                    }
                    if (systemic || decided()) break;
                    console.log(`[${index + 1}/${cases.length}] ${scenario.id} ${!isRejected() ? "accepted" : throttled ? "throttled by the service" : "rejected"} in run ${attempts}; asking again, unchanged.`);
                    mark(throttled ? "waiting out a service throttle" : "waiting to ask a rejected question again");
                    try {
                        // Another lane may stop the suite during these waits; one more run could not change its verdict.
                        // After a throttle, wait out the reported deadline and at least one full quota window since the refusal.
                        const quietMs = Math.max(pauseMs, throttled ? throttleRetryQuietMs : 0);
                        if (!await waited((signal) => waitForCooldown(quietMs, signal))) break;
                        mark("waiting for running deployment workflows");
                        if (!await waited((signal) => beforeCase(scenario, signal))) break;
                        if (!await waited(renewLane)) break;
                        run = await runAttempt();
                    } catch (error) {
                        // The suite is stopping; the runs this case already had stay on record.
                        results.push(settle());
                        throw error;
                    }
                    throttled = noteThrottle(run.result);
                    attempts++;
                }
                const row = settle();
                const { result, failures } = row;
                mark("recording a result");
                if (retainedCapture && failures.length === 0) {
                    try {
                        const location = await privateDiagnosticsLocation(
                            captureDirectory, output, diagnosticsSourceRoot,
                        );
                        await Promise.all([
                            rm(join(location, `${scenario.id}.json`), { force: true }),
                            rm(join(location, `${scenario.id}.json.tmp`), { force: true }),
                        ]);
                    } catch {
                        runFailure = new Error(
                            "Private evaluation diagnostics cleanup failed; passing captures could not be removed.",
                        );
                        throw runFailure;
                    }
                }
                await writeFile(
                    resolve(output, `${scenario.id}.json`),
                    JSON.stringify(publishableResult(result, publishAnswers)),
                );
                results.push(row);
                await report();
                controller.signal.throwIfAborted();
                console.log(renderLogLine({
                    index,
                    total: cases.length,
                    scenario,
                    row: { ...row, result: publishableResult(result, publishAnswers) },
                    color: environment.GITHUB_ACTIONS === "true" || Boolean(environment.FORCE_COLOR),
                }));
                // The run already failed; fail-fast starts no further case in any lane. CI leaves it off, so one run names
                // every failed case instead of only the first. An amber result is not a failed eval and never stops the run.
                if (failFast && statusOf(scenario, { failures }) === "fail") {
                    failedFast ??= scenario.id;
                    halted.abort();
                    return;
                }
            }
        };
        const outcomes = await Promise.allSettled([...lanes.values()].map((planned) =>
            runLane(planned).catch((error) => {
                // One broken lane invalidates the suite; stop the others' owned children too.
                if (!controller.signal.aborted) controller.abort(error);
                throw error;
            })));
        const rejected = outcomes.find((outcome) => outcome.status === "rejected");
        // The lane that broke first aborted the others; its error, not their aborts, says what went wrong.
        if (rejected) throw controller.signal.reason instanceof Error ? controller.signal.reason : rejected.reason;
        if (systemic)
            runFailure = new Error(
                `${firstRejections} questions were rejected on their first run, which is not chance: the candidate or a service it needs is broken. ${cases.length - results.length} cases were not run.`,
            );
        else if (failedFast)
            runFailure = new Error(
                `Fail-fast: ${failedFast} failed; the remaining ${cases.length - results.length} cases were not run.`,
            );
    } catch (error) {
        const step = typeof error?.evaluationStep === "string" ? error.evaluationStep : "";
        runFailure ??= new Error(
            `Evaluation execution failed${step ? ` while ${step}` : ""}; no remaining cases will run.`,
        );
    } finally {
        if (retainedCapture) {
            try {
                const location = await privateDiagnosticsLocation(
                    captureDirectory, output, diagnosticsSourceRoot,
                );
                await writeFile(
                    join(location, "diagnostics.json"),
                    JSON.stringify({
                        sha, suiteHash, cases,
                        completed: results.length,
                        results: results.filter((row) => row.failures.length > 0),
                        firstRuns,
                        failure: runFailure?.message ?? null,
                    }, null, 2),
                    { mode: 0o600, flag: "wx" },
                );
            } catch {
                const failure = "Private evaluation diagnostics retention failed; local captures may be incomplete.";
                runFailure = new Error(
                    runFailure ? `${runFailure.message} ${failure}` : failure,
                );
            }
        } else {
            const failed = results.filter((row) => row.failures.length > 0);
            if (encryptDiagnosticsTo && (failed.length > 0 || firstRuns.length > 0 || runFailure)) {
                try {
                    // A timed-out case has no result; its unfinished capture is the only evidence.
                    const rows = await Promise.all(failed.map(async (row) => ({
                        ...row,
                        unfinishedCapture: row.result === null
                            ? await readFile(resolve(captureDirectory, `${row.id}.json.tmp`), "utf8").catch(() => null)
                            : null,
                    })));
                    const plaintext = Buffer.from(JSON.stringify({
                        sha, suiteHash, completed: results.length,
                        results: rows, firstRuns, failure: runFailure?.message ?? null,
                    }));
                    await writeFile(
                        resolve(output, ENCRYPTED_DIAGNOSTICS_FILE),
                        JSON.stringify(encryptDiagnostics(plaintext, encryptDiagnosticsTo)),
                    );
                } catch {
                    const failure = "Encrypted evaluation diagnostics could not be written.";
                    runFailure = new Error(
                        runFailure ? `${runFailure.message} ${failure}` : failure,
                    );
                }
            }
            try {
                await rm(captureDirectory, { recursive: true, force: true });
            } catch {
                runFailure ??= new Error("Private evaluation capture cleanup failed.");
            }
        }
        try {
            // Lane profiles hold evaluation tokens and never outlive the suite.
            await Promise.all(laneProfiles.map((profile) =>
                rm(profile, { recursive: true, force: true })));
        } catch {
            runFailure ??= new Error("Evaluation identity profile cleanup failed.");
        }
        try {
            finalVerdict = await report();
            onFinish(
                [...results].sort((left, right) => plannedOrder.get(left.id) - plannedOrder.get(right.id))
                    .map((row) => ({ ...row, result: publishableResult(row.result, publishAnswers) })),
                finalVerdict,
            );
        } finally {
            signals.removeListener("SIGINT", interrupt);
            signals.removeListener("SIGTERM", terminate);
        }
    }
    if (runFailure) throw runFailure;
    return finalVerdict;
}

export async function terminateProcessTree(
    child,
    platform = process.platform,
    execute = promisify(execFile),
    kill = process.kill.bind(process),
) {
    if (!Number.isSafeInteger(child.pid) || child.pid <= 0)
        throw new Error("Evaluation child process has no valid PID.");
    if (platform === "win32") {
        await execute(
            "taskkill",
            ["/PID", String(child.pid), "/T", "/F"],
            { windowsHide: true, timeout: 10000 },
        );
    } else {
        try {
            kill(-child.pid, "SIGKILL");
        } catch (error) {
            if (error.code !== "ESRCH") throw error;
        }
    }
}

export async function executeCase(
    scenario,
    resultPath,
    sha,
    suiteHash,
    spawnProcess = spawn,
    {
        signal,
        signals = process,
        terminateTree = terminateProcessTree,
        startTimer = setTimeout,
        cancelTimer = clearTimeout,
        azureConfigDirectory,
    } = {},
) {
    signal?.throwIfAborted();
    await Promise.all([
        rm(resultPath, { force: true }),
        rm(`${resultPath}.tmp`, { force: true }),
    ]);
    signal?.throwIfAborted();
    return new Promise((resolveResult, rejectResult) => {
        const child = spawnProcess(
            "dotnet",
            [
                process.env.EVAL_RUNNER_DLL ??
                    "tests/LiveEvaluations/bin/Release/net11.0/LiveEvaluations.dll",
            ],
            {
                cwd: repositoryRoot,
                env: {
                    ...process.env,
                    ...(azureConfigDirectory ? { AZURE_CONFIG_DIR: azureConfigDirectory } : {}),
                    EVAL_CASE_ID: scenario.id,
                    EVAL_QUESTION: scenario.question,
                    EVAL_RUBRIC: scenario.rubric,
                    EVAL_REQUIRED_TOOLS: scenario.requiredTools.join(","),
                    EVAL_FORBIDDEN_TOOLS: scenario.forbiddenTools.join(","),
                    EVAL_MAX_TOOL_CALLS: String(scenario.maxToolCalls),
                    EVAL_MAX_DURATION_SECONDS: String(
                        scenario.maxDurationSeconds,
                    ),
                    EVAL_SIGNED_OUT: scenario.signedOut ? "true" : "false",
                    EVAL_RESULT_PATH: resultPath,
                    EVAL_EXPECTED_SHA: sha,
                    EVAL_SUITE_HASH: suiteHash,
                },
                stdio: ["ignore", "ignore", "ignore"],
                detached: process.platform !== "win32",
            },
        );
        let timedOut = false;
        let completed = false;
        let interrupted, termination;
        const terminate = (error) => {
            if (completed) return;
            interrupted ??= error;
            if (termination) return;
            timedOut = true;
            termination = Promise.resolve().then(() => terminateTree(child));
            termination.catch(() => complete(-1));
        };
        const timer = startTimer(
            () => terminate(),
            (scenario.maxDurationSeconds + 330) * 1000,
        );
        const interrupt = () => terminate(interruption("SIGINT"));
        const stop = () => terminate(interruption("SIGTERM"));
        const abort = () => terminate(signal.reason);
        const failed = () => complete(-1);
        const complete = async (code) => {
            if (completed) return;
            completed = true;
            cancelTimer(timer);
            signals.removeListener("SIGTERM", stop);
            signals.removeListener("SIGINT", interrupt);
            signal?.removeEventListener("abort", abort);
            child.removeListener("error", failed);
            child.removeListener("close", complete);
            try {
                await termination;
                if (interrupted) rejectResult(interrupted);
                else resolveResult(timedOut ? -1 : (code ?? -1));
            } catch {
                rejectResult(new Error(
                    "The owned evaluation process tree could not be terminated.",
                ));
            }
        };
        child.once("error", failed);
        child.once("close", complete);
        if (signal) {
            signal.addEventListener("abort", abort, { once: true });
            if (signal.aborted) abort();
        } else {
            signals.on("SIGTERM", stop);
            signals.on("SIGINT", interrupt);
        }
    });
}

async function main() {
    const cases = buildSuite();
    const sha = process.env.GITHUB_SHA ?? process.env.EVAL_EXPECTED_SHA;
    if (!sha || !/^[a-f0-9]{40}$/i.test(sha))
        throw new Error("The candidate commit SHA is required.");
    const suiteHash = createHash("sha256")
        .update(JSON.stringify(cases))
        .digest("hex");
    const output = resolve(
        process.env.EVAL_OUTPUT_DIRECTORY ?? "TestResults/live-evaluations",
    );
    const classification = process.env.EVAL_DATA_CLASSIFICATION ?? "";
    const publishAnswers =
        classification === "synthetic" ||
        (classification !== "internal-test" &&
            process.env.GITHUB_ACTIONS !== "true");
    await mkdir(output, { recursive: true });
    const initialVerdict = evaluateSuite(cases, [], sha, suiteHash);
    await writeFile(
        resolve(output, "summary.md"),
        renderSummary(cases, [], initialVerdict, sha, publishAnswers),
    );
    assertLocalPrivateDiagnostics(
        process.env.EVAL_PRIVATE_DIAGNOSTICS_DIRECTORY, process.env,
    );
    const encryptDiagnosticsTo = diagnosticsRecipient(process.env.EVAL_DIAGNOSTICS_CERT);
    for (const name of [
        "EVAL_MODEL_ENDPOINT",
        "EVAL_MODEL",
        "EVAL_JUDGE_MODEL",
        "EVAL_TENANT_ID",
        "EVAL_SUBSCRIPTION_IDS",
    ])
        if (!process.env[name]?.trim())
            throw new Error(
                `Required evaluation configuration missing: ${name}.`,
            );
    if (
        process.env.GITHUB_ACTIONS === "true" &&
        !["synthetic", "internal-test"].includes(classification)
    )
        throw new Error(
            "Set EVAL_DATA_CLASSIFICATION to synthetic (answers published) or internal-test (verdicts only).",
        );
    if (cases.length !== LIVE_SUITE_SIZE)
        throw new Error(`The curated live suite must contain exactly ${LIVE_SUITE_SIZE} distinct questions.`);
    await assertCandidateRevision(sha);
    const only = process.env.EVAL_ONLY_IDS?.split(",").filter(Boolean) ?? [];
    if (only.length && process.env.GITHUB_ACTIONS === "true")
        throw new Error(
            "EVAL_ONLY_IDS is a local diagnostic filter and cannot run in CI.",
        );
    const planned = only.length
        ? cases.filter((item) => only.includes(item.id))
        : cases;
    const verdict = await runCases(
        planned,
        output,
        sha,
        suiteHash,
        executeCase,
        refreshEvaluationIdentity,
        publishAnswers,
        Math.min(
            Math.max(Number(process.env.EVAL_CASE_PAUSE_SECONDS ?? 20) || 0, 0),
            120,
        ) * 1000,
        {
            privateDiagnosticsDirectory:
                process.env.EVAL_PRIVATE_DIAGNOSTICS_DIRECTORY,
            failFast: process.env.EVAL_FAIL_FAST === "true",
            sampling: MAJORITY_OF_FIVE,
            maxFirstRejections: SYSTEMIC_FIRST_REJECTIONS,
            laneOf: evaluationLane,
            throttleRetryQuietMs: COST_QUOTA_WINDOW_MS,
            encryptDiagnosticsTo,
            onFinish: (finished, finalVerdict) => {
                if (process.env.GITHUB_ACTIONS !== "true") return;
                for (const line of renderAnnotations(planned, finished, {
                    title: GATE_PRESENTATION.title,
                    accepted: finalVerdict.accepted,
                }))
                    console.log(line);
            },
        },
    );
    if (!verdict.accepted) process.exitCode = 1;
}

// Entra ID or GitHub's OIDC endpoint can refuse a sign-in for longer than a few seconds. Three attempts, 10 s and then 30 s
// apart, ride out such a hiccup before the suite stops: run 39459732793 lost a stage after two passing cases on a single
// attempt, and run 42884448429 stopped after twelve passing cases when the one 10-second retry failed as well.
export const IDENTITY_RENEWAL_BACKOFF_MS = Object.freeze([10000, 30000]);

export async function refreshEvaluationIdentity(
    environment = process.env,
    request = fetch,
    execute = promisify(execFile),
    pause = (milliseconds) => delay(milliseconds),
) {
    if (environment.GITHUB_ACTIONS !== "true") return;
    for (let attempt = 0; ; attempt++) {
        try {
            return await renewEvaluationIdentityOnce(environment, request, execute);
        } catch (error) {
            if (attempt >= IDENTITY_RENEWAL_BACKOFF_MS.length) {
                // The suite failure names the renewal step that failed, never the error's own text, which may carry a
                // token or a tenant detail.
                error.evaluationStep = `renewing the evaluation sign-in (${error.renewalStage ?? "an unknown step"} failed${error.renewalTimedOut ? " by timing out" : ""}, ${attempt + 1} attempts)`;
                throw error;
            }
            await pause(IDENTITY_RENEWAL_BACKOFF_MS[attempt]);
        }
    }
}

async function renewEvaluationIdentityOnce(environment, request, execute) {
    let stage = "checking the identity configuration";
    try {
        for (const key of [
            "ACTIONS_ID_TOKEN_REQUEST_URL",
            "ACTIONS_ID_TOKEN_REQUEST_TOKEN",
            "EVAL_CLIENT_ID",
            "EVAL_TENANT_ID",
            "EVAL_LOGIN_SUBSCRIPTION",
        ])
            if (!environment[key])
                throw new Error("Missing identity configuration.");
        const url = new URL(environment.ACTIONS_ID_TOKEN_REQUEST_URL);
        if (url.protocol !== "https:")
            throw new Error("Invalid identity endpoint.");
        url.searchParams.set("audience", "api://AzureADTokenExchange");
        stage = "the GitHub OIDC token request";
        const response = await request(url, {
            headers: {
                Authorization: `Bearer ${environment.ACTIONS_ID_TOKEN_REQUEST_TOKEN}`,
            },
            signal: AbortSignal.timeout(30000),
            redirect: "error",
        });
        if (!response.ok) throw new Error("Identity request failed.");
        const token = (await response.json()).value;
        if (typeof token !== "string" || !token)
            throw new Error("Identity token missing.");
        stage = "az login";
        await execute(
            "az",
            [
                "login",
                "--service-principal",
                "--username",
                environment.EVAL_CLIENT_ID,
                "--tenant",
                environment.EVAL_TENANT_ID,
                "--federated-token",
                token,
                "--output",
                "none",
            ],
            { timeout: 60000, env: environment },
        );
        stage = "az account set";
        await execute(
            "az",
            [
                "account",
                "set",
                "--subscription",
                environment.EVAL_LOGIN_SUBSCRIPTION,
            ],
            { timeout: 30000, env: environment },
        );
    } catch (error) {
        // Only the step and whether it timed out leave this function: the original error may hold the token or tenant.
        throw Object.assign(new Error(
            "Evaluation OIDC renewal failed; no remaining cases or deployment can be accepted.",
        ), {
            renewalStage: stage,
            renewalTimedOut: error?.killed === true || error?.name === "TimeoutError" || error?.code === "ETIMEDOUT",
        });
    }
}

if (
    process.argv[1] &&
    import.meta.url === pathToFileURL(resolve(process.argv[1])).href
)
    main().catch((error) => {
        console.error(`Live evaluation gate failed: ${error.message}`);
        process.exitCode = 1;
    });
