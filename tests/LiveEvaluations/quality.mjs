// The AI quality report: node tests/LiveEvaluations/quality.mjs
//
// Runs the fifteen most important evals the deployment gate does not (CORE_STAGES: the start-page questions customers
// asked most, four cost questions, four trust guarantees including a signed-out user, and another language) against
// the same candidate handler, tools and judge, and reports each one red or green; EVAL_SCOPE=all runs every extended
// scenario locally. It never blocks a deployment: the gate in suite.mjs stays at its 23 curated scenarios. A
// rejected answer is decided like a gate case, by a majority of up to five unchanged runs, so chance does not turn the
// report red. A stage is red when one of its evals loses that majority; the scoreboard, when the share of scored evals
// that pass drops below the quality bar; either, when it cannot complete.

import { createHash } from "node:crypto";
import { execFile } from "node:child_process";
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { pathToFileURL } from "node:url";
import { promisify } from "node:util";
import { GROUP_META, renderAnnotations, renderHtml, scoreboard } from "./report.mjs";
import { CORE_STAGES, buildCoreSuite, buildExtendedSuite, extendedLane, stageTitle } from "./scenarios.mjs";
import {
    COST_QUOTA_WINDOW_MS,
    MAJORITY_OF_FIVE,
    assertCandidateRevision,
    diagnosticsRecipient,
    executeCase,
    refreshEvaluationIdentity,
    renderSummary,
    runCases,
} from "./suite.mjs";

export const DEFAULT_QUALITY_THRESHOLD = 0.8;

// Workflows that run the deployment gate (the reusable gate reports under its caller's name).
export const GATE_WORKFLOWS = Object.freeze([
    "Deploy main to production",
    "Deploy feature branch to test slot",
    "Live AI evaluation gate",
]);
const GATE_POLL_MS = 60 * 1000;
// All the waiting one stage may do. It covers several gates (about 12 minutes each) and leaves four hours of the stage's
// five for its evals, so a stage never runs out of time by waiting.
export const MAX_GATE_WAIT_MS = 60 * 60 * 1000;

// Counts deployment workflows that are running or queued, through the GitHub CLI the workflow already authenticates.
// Returns null when none was seen but a lookup failed: unknown is neither busy nor free. A stopped run ends the lookup.
export async function countRunningGates(execute = promisify(execFile), repository = process.env.GITHUB_REPOSITORY, signal) {
    if (!repository) return 0;
    let busy = 0;
    let unknown = false;
    for (const status of ["in_progress", "queued"]) {
        try {
            const { stdout } = await execute("gh", [
                "run", "list", "--repo", repository, "--status", status, "--limit", "50",
                "--json", "workflowName", "--jq", "[.[].workflowName]",
            ], { timeout: 30000, signal });
            busy += JSON.parse(stdout).filter((name) => GATE_WORKFLOWS.includes(name)).length;
        } catch {
            signal?.throwIfAborted();
            unknown = true;
        }
    }
    return busy === 0 && unknown ? null : busy;
}

// Both tiers share the tenant's Cost Management quota, which the gate cannot tolerate being throttled. Before every run of
// a case this report waits while a deployment workflow is running, so a release that starts mid-report is never throttled by
// the report's next case. An unknown answer waits too, because a gate may be running. The waiting is bounded per stage:
// after that the evals go on with a warning, since the gate asks a throttled question again but a stage that waited past
// its own time limit would turn red without having run its evals.
export function yieldToGates({
    count = (signal) => countRunningGates(undefined, undefined, signal),
    sleep = (milliseconds, signal) => delay(milliseconds, undefined, { signal }),
    log = console.log,
    pollMs = GATE_POLL_MS,
    maxWaitMs = MAX_GATE_WAIT_MS,
    now = Date.now,
} = {}) {
    // Lanes wait side by side, so the stage's waiting is the time in which at least one of them waited.
    let waitedMs = 0;
    let waiting = 0;
    let since = 0;
    let exhausted = false;
    const spentMs = () => waitedMs + (waiting > 0 ? now() - since : 0);
    return async (scenario, signal) => {
        if (exhausted) return;
        let busy = await count(signal);
        if (busy === 0) return;
        if (waiting++ === 0) since = now();
        try {
            let announced;
            for (; busy !== 0; busy = await count(signal)) {
                if (spentMs() >= maxWaitMs) {
                    if (!exhausted)
                        log(`::warning::Waited ${Math.round(maxWaitMs / 60000)} minutes for deployment workflows in this stage; its remaining evals run without waiting.`);
                    exhausted = true;
                    return;
                }
                const reason = busy === null
                    ? "GitHub did not say whether a deployment workflow is running; asking again"
                    : `${busy} deployment workflow(s) running; the report yields to them`;
                if (announced !== (busy === null)) log(`Pausing before "${scenario.label ?? scenario.id}": ${reason}.`);
                announced = busy === null;
                await sleep(pollMs, signal);
            }
            log("No deployment workflow is running; resuming.");
        } finally {
            if (--waiting === 0) waitedMs += now() - since;
        }
    };
}

// The log is parsed for workflow commands line by line, so an input must never reach it with a line break.
export const oneLine = (value) => String(value).replace(/[\u0000-\u001f\u007f]+/g, " ").trim();

// The verdict of an extended run. Per-scenario failures are results, not defects of the run: the run is accepted when
// it is complete, matches the extended definitions, and enough of the scored scenarios pass.
export function evaluateQuality(cases, results, sha, suiteHash, { expected, threshold = DEFAULT_QUALITY_THRESHOLD }) {
    const failures = [];
    const definitions = new Map(expected.map((scenario) => [scenario.id, scenario]));
    if (cases.some((scenario) => JSON.stringify(scenario) !== JSON.stringify(definitions.get(scenario.id))))
        failures.push("Planned scenarios must match the extended suite definitions.");
    if (
        new Set(cases.map((scenario) => scenario.id)).size !== cases.length ||
        new Set(cases.map((scenario) => scenario.question)).size !== cases.length
    )
        failures.push("Duplicate planned scenarios.");
    const planned = new Set(cases.map((scenario) => scenario.id));
    const seen = new Set();
    for (const row of results) {
        if (seen.has(row.id)) failures.push("Duplicate scenario result.");
        seen.add(row.id);
        if (!planned.has(row.id)) failures.push("Unplanned result.");
    }
    if (results.length !== cases.length) failures.push("Missing or extra scenario results.");
    const board = scoreboard(cases, results);
    // Amber scenarios are not scored, so a group made only of known limitations has nothing to score; that is a
    // result, not a defect (a missing result is caught above).
    if (board.scored === 0) {
        if (!board.known) failures.push("No scenario was scored.");
    } else if (board.passRate < threshold)
        failures.push(`${Math.round(board.passRate * 100)}% of scored scenarios passed, below the ${Math.round(threshold * 100)}% quality bar.`);
    return {
        accepted: failures.length === 0,
        selection: "extended",
        required: cases.length,
        planned: cases.length,
        completed: results.length,
        passed: board.passed,
        failed: board.failed,
        knownLimitations: board.known,
        passRate: board.passRate,
        threshold,
        failures,
    };
}

// Groups and scenario ids both come from workflow inputs; either narrows the run, and both together intersect.
export function selectScenarios(all, groupsText = "", idsText = "") {
    const list = (text) => String(text ?? "").split(",").map((item) => item.trim()).filter(Boolean);
    const groups = list(groupsText);
    const ids = list(idsText);
    const quoted = (items) => items.map((item) => JSON.stringify(oneLine(item).slice(0, 40))).join(", ");
    const unknown = groups.filter((group) => !GROUP_META[group]);
    // Names come from a workflow input: quoted and stripped of control characters, never echoed raw.
    if (unknown.length) throw new Error(`Unknown scenario group: ${quoted(unknown)}.`);
    const known = new Set(all.map((scenario) => scenario.id));
    const strangers = ids.filter((id) => !known.has(id));
    if (strangers.length) throw new Error(`Unknown scenario id: ${quoted(strangers)}.`);
    return all.filter((scenario) =>
        (!groups.length || groups.includes(scenario.group)) && (!ids.length || ids.includes(scenario.id)));
}

export function parseThreshold(text) {
    if (text === undefined || text === "") return DEFAULT_QUALITY_THRESHOLD;
    const value = Number(text);
    if (!Number.isFinite(value) || value < 0 || value > 100)
        throw new Error("EVAL_QUALITY_THRESHOLD must be a percentage from 0 to 100.");
    return value / 100;
}

export function presentationFor(cases, threshold, partial) {
    return {
        title: "AI Quality Report",
        tierNote: partial
            ? `${cases.length} chosen evals beyond the deployment gate`
            : `the ${cases.length} most important evals beyond the deployment gate`,
        threshold,
        required: cases.length,
        intro: [
            "The deployment gate stays at its 23 curated scenarios and decides whether a build ships. This report adds the evals that matter most beyond it: the start-page questions customers asked most in an audit of real conversations (rewritten as synthetic wording), the cost questions closest to a FinOps team's day, trust guarantees and another language. It never blocks a deployment; an eval that keeps passing here is a candidate for the gate.",
            "",
            "Real model calls through the candidate chat handler and tools, with a separate structured judge. An amber eval failed only because of a documented limitation. Test-host authentication is not a browser sign-in test.",
        ],
    };
}

// The report's pipeline: one job per stage of the core evals (CORE_STAGES), so the run graph reads 🧭 plan → stages →
// 🏁 scoreboard with a green or red box per stage. A stage is green only when none of its evals is red (a known
// limitation stays amber); "Re-run failed jobs" re-runs only the red stages; the scoreboard applies the quality bar.
export const STAGE_LAYOUT = "stage";
// A stage has at most six evals, so three first rejections already point to a broken candidate or service, not to chance.
export const STAGE_FIRST_REJECTIONS = 3;

export function stagePresentationFor(group, cases) {
    return {
        title: stageTitle(group),
        tierNote: `AI quality report · ${cases.length} eval${cases.length === 1 ? "" : "s"} in this stage`,
        threshold: null,
        required: cases.length,
        heatmap: false,
        intro: [
            "One stage of the AI quality report. It is green only when every eval in it passes; a known limitation stays amber and does not fail it. An eval whose first answer is rejected is asked again, unchanged, until three later answers are accepted or three in all are rejected; a pass that needed this is marked unstable, and three evals rejected on their first run stop the stage. Each eval below says what it checks, what the agent did, what the judge scored and why. The 🏁 Scoreboard job combines every stage.",
        ],
    };
}

// Stage artifacts are named ai-quality-stage-<group>-<attempt>; a re-run of a failed stage uploads a new attempt and
// the newest attempt of each stage wins.
export const STAGE_ARTIFACT = /^ai-quality-stage-([a-z-]+)-(\d+)$/;

// actions/download-artifact extracts a lone matching artifact straight into its path instead of into a folder named
// after it, which is what a re-test of one stage's evals leaves. Its stage is the one every one of its evals belongs to,
// read from the core suite rather than from a name inside the artifact.
async function lonelyStageReport(directory, names) {
    if (!names.some((entry) => entry.isFile() && entry.name === "results.json")) return null;
    try {
        const report = JSON.parse(await readFile(join(directory, "results.json"), "utf8"));
        const stageOf = new Map(buildCoreSuite().map((scenario) => [scenario.id, scenario.group]));
        const groups = new Set([report.cases, report.results].filter(Array.isArray).flat().map((item) => stageOf.get(item?.id)));
        groups.delete(undefined);
        return groups.size === 1 ? { group: [...groups][0], report } : null;
    } catch {
        return null;
    }
}

export async function readStageReports(directory) {
    const latest = new Map();
    let names = [];
    try {
        names = await readdir(directory, { withFileTypes: true });
    } catch {
        return latest;
    }
    const lonely = await lonelyStageReport(directory, names);
    if (lonely) latest.set(lonely.group, { attempt: Number(process.env.GITHUB_RUN_ATTEMPT) || 1, report: lonely.report });
    for (const entry of names) {
        const match = entry.isDirectory() ? STAGE_ARTIFACT.exec(entry.name) : null;
        if (!match || !CORE_STAGES.some((stage) => stage.group === match[1])) continue;
        const attempt = Number(match[2]);
        if (latest.has(match[1]) && latest.get(match[1]).attempt >= attempt) continue;
        try {
            const report = JSON.parse(await readFile(join(directory, entry.name, "results.json"), "utf8"));
            latest.set(match[1], { attempt, report });
        } catch {
            // A stage whose job ended before writing results leaves its evals "not run".
        }
    }
    return latest;
}

// The overall picture from every stage's results: only rows for planned evals of this revision count, a stage's
// artifact counts only for its own evals, and answers are published only when every stage published them.
export function combineReports(cases, reports, sha) {
    const groupOf = new Map(cases.map((scenario) => [scenario.id, scenario.group]));
    const results = [];
    let publishAnswers = reports.size > 0;
    for (const [group, { report }] of reports) {
        if (report?.sha !== sha || !Array.isArray(report.results)) continue;
        publishAnswers &&= report.publishAnswers === true;
        for (const row of report.results)
            if (groupOf.get(row?.id) === group && Array.isArray(row.failures)) results.push(row);
    }
    const order = new Map(cases.map((scenario, index) => [scenario.id, index]));
    results.sort((left, right) => order.get(left.id) - order.get(right.id));
    const seen = new Set();
    return { results: results.filter((row) => !seen.has(row.id) && seen.add(row.id)), publishAnswers };
}

// Links each eval in the scoreboard to the stage job that ran it, from `gh api .../jobs`.
export function jobLinks(jobs, cases) {
    const links = {};
    if (!Array.isArray(jobs)) return links;
    for (const scenario of cases) {
        const job = jobs.filter((item) => item?.name === stageTitle(scenario.group) && typeof item.url === "string").at(-1);
        if (job && /^https:\/\/github\.com\/[\w.-]+\/[\w.-]+\/actions\/runs\/\d+\/job\/\d+$/.test(job.url)) links[scenario.id] = job.url;
    }
    return links;
}

// The evals a run covers: the core set by default, every extended scenario with EVAL_SCOPE=all (local exploration).
export function suiteFor(scope = "") {
    if (!["", "core", "all"].includes(scope)) throw new Error("EVAL_SCOPE must be core or all.");
    return scope === "all" ? buildExtendedSuite() : buildCoreSuite();
}

async function merge(directory, jobsFile) {
    const sha = process.env.GITHUB_SHA ?? process.env.EVAL_EXPECTED_SHA;
    if (!sha || !/^[a-f0-9]{40}$/i.test(sha)) throw new Error("The candidate commit SHA is required.");
    const expected = buildCoreSuite();
    const cases = selectScenarios(expected, process.env.EVAL_GROUPS, process.env.EVAL_SCENARIOS);
    const threshold = parseThreshold(process.env.EVAL_QUALITY_THRESHOLD);
    const output = resolve(process.env.EVAL_OUTPUT_DIRECTORY ?? "TestResults/live-evaluations");
    const reports = await readStageReports(resolve(directory));
    const { results, publishAnswers } = combineReports(cases, reports, sha);
    let jobs = [];
    try {
        jobs = JSON.parse(await readFile(resolve(jobsFile), "utf8"));
    } catch {
        // Links are a convenience; the scoreboard stands without them.
    }
    const suiteHash = createHash("sha256").update(JSON.stringify(cases)).digest("hex");
    const verdict = evaluateQuality(cases, results, sha, suiteHash, { expected, threshold });
    const presentation = { ...presentationFor(cases, threshold, cases.length !== expected.length), links: jobLinks(jobs, cases) };
    await mkdir(output, { recursive: true });
    await writeFile(resolve(output, "results.json"), JSON.stringify({ sha, suiteHash, cases, results, verdict, publishAnswers }, null, 2));
    await writeFile(resolve(output, "summary.md"), renderSummary(cases, results, verdict, sha, publishAnswers, presentation));
    await writeFile(resolve(output, "ai-quality-report.html"), renderHtml(cases, results, {
        title: presentation.title, accepted: verdict.accepted, sha, publishAnswers,
        tierNote: presentation.tierNote, threshold, generatedAt: new Date().toISOString(),
    }));
    if (process.env.GITHUB_ACTIONS === "true")
        for (const line of renderAnnotations(cases, results, { title: presentation.title, accepted: verdict.accepted }, 10, { failures: false }))
            console.log(line);
    if (!verdict.accepted) process.exitCode = 1;
}

async function main() {
    if (process.argv[2] === "--plan") {
        // Only the scoreboard applies the bar, after every stage ran; a bad value or selection must stop the run before.
        parseThreshold(process.env.EVAL_QUALITY_THRESHOLD);
        const cases = selectScenarios(buildCoreSuite(), process.env.EVAL_GROUPS, process.env.EVAL_SCENARIOS);
        if (!cases.length) throw new Error("No scenario matches the selection.");
        const stages = CORE_STAGES.map((stage) => stage.group).filter((group) => cases.some((scenario) => scenario.group === group));
        console.log(`stages=${JSON.stringify(stages)}`);
        console.log(`count=${cases.length}`);
        return;
    }
    if (process.argv[2] === "--merge") {
        await merge(process.argv[3] ?? "TestResults/stages", process.argv[4] ?? "TestResults/jobs.json");
        return;
    }
    const sha = process.env.GITHUB_SHA ?? process.env.EVAL_EXPECTED_SHA;
    if (!sha || !/^[a-f0-9]{40}$/i.test(sha)) throw new Error("The candidate commit SHA is required.");
    const only = process.env.EVAL_ONLY_IDS?.split(",").filter(Boolean) ?? [];
    if (only.length && process.env.GITHUB_ACTIONS === "true")
        throw new Error("EVAL_ONLY_IDS is a local diagnostic filter and cannot run in CI.");
    if (process.env.GITHUB_ACTIONS === "true" && process.env.EVAL_PRIVATE_DIAGNOSTICS_DIRECTORY)
        throw new Error("Private evaluation diagnostics are local-only and cannot be configured in CI.");
    const stageLayout = process.env.EVAL_REPORT_LAYOUT === STAGE_LAYOUT;
    const stage = process.env.EVAL_STAGE?.trim() ?? "";
    if (stageLayout && !CORE_STAGES.some((item) => item.group === stage))
        throw new Error("The stage layout runs exactly one core stage, named by EVAL_STAGE.");
    const expected = stageLayout ? buildCoreSuite() : suiteFor(process.env.EVAL_SCOPE?.trim());
    const selected = selectScenarios(expected, stageLayout ? stage : process.env.EVAL_GROUPS, process.env.EVAL_SCENARIOS);
    const cases = only.length ? selected.filter((scenario) => only.includes(scenario.id)) : selected;
    if (!cases.length) throw new Error("No scenario matches the selection.");
    // A stage is red when any of its evals is red; the overall bar belongs to the scoreboard.
    const threshold = stageLayout ? 1 : parseThreshold(process.env.EVAL_QUALITY_THRESHOLD);
    const suiteHash = createHash("sha256").update(JSON.stringify(cases)).digest("hex");
    const output = resolve(process.env.EVAL_OUTPUT_DIRECTORY ?? "TestResults/live-evaluations");
    const classification = process.env.EVAL_DATA_CLASSIFICATION ?? "";
    const publishAnswers =
        classification === "synthetic" ||
        (classification !== "internal-test" && process.env.GITHUB_ACTIONS !== "true");
    const presentation = stageLayout
        ? stagePresentationFor(stage, cases)
        : presentationFor(cases, threshold, cases.length !== expected.length);
    const evaluate = (planned, results, commit, hash) =>
        evaluateQuality(planned, results, commit, hash, { expected, threshold });
    await mkdir(output, { recursive: true });
    await writeFile(
        resolve(output, "summary.md"),
        renderSummary(cases, [], evaluate(cases, [], sha, suiteHash), sha, publishAnswers, presentation),
    );
    for (const name of ["EVAL_MODEL_ENDPOINT", "EVAL_MODEL", "EVAL_JUDGE_MODEL", "EVAL_TENANT_ID", "EVAL_SUBSCRIPTION_IDS"])
        if (!process.env[name]?.trim()) throw new Error(`Required evaluation configuration missing: ${name}.`);
    if (process.env.GITHUB_ACTIONS === "true" && !["synthetic", "internal-test"].includes(classification))
        throw new Error("Set EVAL_DATA_CLASSIFICATION to synthetic (answers published) or internal-test (verdicts only).");
    const encryptDiagnosticsTo = diagnosticsRecipient(process.env.EVAL_DIAGNOSTICS_CERT);
    await assertCandidateRevision(sha);
    const verdict = await runCases(
        cases,
        output,
        sha,
        suiteHash,
        executeCase,
        refreshEvaluationIdentity,
        publishAnswers,
        Math.min(Math.max(Number(process.env.EVAL_CASE_PAUSE_SECONDS ?? 20) || 0, 0), 120) * 1000,
        {
            privateDiagnosticsDirectory: process.env.EVAL_PRIVATE_DIAGNOSTICS_DIRECTORY,
            // As in the gate: one rejected answer decides nothing, and every eval gets its verdict, so one report names
            // every failed eval. This replaced "one failed answer cancels the whole report" on 26 December 2026.
            failFast: process.env.EVAL_FAIL_FAST === "true",
            sampling: MAJORITY_OF_FIVE,
            maxFirstRejections: stageLayout ? STAGE_FIRST_REJECTIONS : Infinity,
            laneOf: extendedLane,
            throttleRetryQuietMs: COST_QUOTA_WINDOW_MS,
            encryptDiagnosticsTo,
            evaluate,
            presentation,
            // In CI the report yields to any running deployment workflow; locally there is nothing to yield to.
            beforeCase: process.env.GITHUB_ACTIONS === "true" ? yieldToGates() : undefined,
            onFinish: (finished, finalVerdict) => {
                if (process.env.GITHUB_ACTIONS !== "true") return;
                for (const line of renderAnnotations(cases, finished, {
                    title: presentation.title,
                    accepted: finalVerdict.accepted,
                }, 10, { notice: !stageLayout }))
                    console.log(line);
            },
        },
    );
    if (!verdict.accepted) process.exitCode = 1;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href)
    main().catch((error) => {
        console.error(`AI quality report failed: ${oneLine(error.message)}`);
        process.exitCode = 1;
    });
