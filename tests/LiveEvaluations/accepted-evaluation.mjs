// Reuses an accepted live evaluation: node tests/LiveEvaluations/accepted-evaluation.mjs find | record started|accepted
//
// A release was judged twice, on its branch and again on main, although a merge of an up-to-date branch changes no file.
// The second verdict tested chance rather than the candidate. The gate records the start of every full evaluation and,
// when it passes, its acceptance, as artifacts named after the exact git tree and evaluation configuration; a later gate
// run of that same tree and configuration takes the acceptance instead of asking every question again. An evaluation that
// started later and was not accepted overrules it, also when that one never got to report its verdict.
// Anything that cannot be confirmed means a full evaluation, never a pass.

import { createHash } from "node:crypto";
import { execFile } from "node:child_process";
import { appendFile, mkdir, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { promisify } from "node:util";

// Everything outside the source tree that decides what was evaluated, with whose access and how it was judged.
export const CONFIGURATION = Object.freeze([
    "EVAL_CLIENT_ID",
    "EVAL_LOGIN_SUBSCRIPTION",
    "EVAL_MODEL_ENDPOINT",
    "EVAL_MODEL",
    "EVAL_JUDGE_MODEL",
    "EVAL_REASONING_EFFORT",
    "EVAL_TENANT_ID",
    "EVAL_SUBSCRIPTION_IDS",
    "EVAL_TOKEN_RESOURCES",
    "EVAL_DATA_CLASSIFICATION",
]);
const OPTIONAL = new Set(["EVAL_TOKEN_RESOURCES"]);

// Pull request runs, also from forks, can upload an artifact under any name; only these runs of this repository's own gate
// are believed. An equal tree also means their workflow files were the ones in this commit.
const TRUSTED_EVENTS = new Set(["push", "workflow_dispatch"]);
const TRUSTED_WORKFLOWS = new Set(["main", "feature", "live-evaluations"].map((name) => `.github/workflows/${name}.yml`));

const treePattern = /^[a-f0-9]{40}$/;

export const RECORDS = Object.freeze(["started", "accepted"]);

export function artifactName(tree, environment, record = "accepted") {
    if (!RECORDS.includes(record)) throw new Error("Record a started or an accepted evaluation.");
    if (!treePattern.test(tree ?? "")) throw new Error("The candidate's git tree is unknown.");
    const values = CONFIGURATION.map((name) => {
        // Exactly as the evaluator receives it: a stray space changes what it sends, so it is another configuration.
        const value = environment[name] ?? "";
        if (!value.trim() && !OPTIONAL.has(name)) throw new Error(`Required evaluation configuration missing: ${name}.`);
        return [name, value];
    });
    // The tenant and subscription IDs in it make the digest unguessable, so the public name discloses none of the values.
    return `${record}-evaluation-${tree}-${createHash("sha256").update(JSON.stringify(values)).digest("hex")}`;
}

export function isTrustedRun(run, tree, repository) {
    return run?.repository?.full_name === repository &&
        run.head_repository?.full_name === repository &&
        TRUSTED_EVENTS.has(run.event) &&
        TRUSTED_WORKFLOWS.has(String(run.path).split("@")[0]) &&
        run.head_commit?.tree_id === tree;
}

async function newestTrusted({ name, tree, repository, get }) {
    const listed = await get(`/repos/${repository}/actions/artifacts?per_page=100&name=${encodeURIComponent(name)}`);
    // A pull request can upload any number of artifacts under this name, which would push a trusted one off the page.
    if (!Array.isArray(listed?.artifacts) || listed.total_count !== listed.artifacts.length)
        throw new Error("The list of recorded evaluations is incomplete.");
    const candidates = listed.artifacts
        .filter((artifact) => artifact?.name === name && artifact.expired === false &&
            Number.isInteger(artifact.workflow_run?.id) && Number.isFinite(Date.parse(artifact.created_at)))
        .sort((left, right) => Date.parse(right.created_at) - Date.parse(left.created_at));
    for (const artifact of candidates) {
        const run = await get(`/repos/${repository}/actions/runs/${artifact.workflow_run.id}`);
        if (isTrustedRun(run, tree, repository)) return { id: artifact.workflow_run.id, createdAt: artifact.created_at };
    }
    return null;
}

export async function findAcceptedRun({ tree, environment, repository, get }) {
    const newest = (record) => newestTrusted({ name: artifactName(tree, environment, record), tree, repository, get });
    const accepted = await newest("accepted");
    if (!accepted) return null;
    const started = await newest("started");
    return started?.id === accepted.id && Date.parse(started.createdAt) <= Date.parse(accepted.createdAt) ? accepted : null;
}

export function reuseSummary(accepted, tree, environment) {
    const url = `${environment.GITHUB_SERVER_URL ?? "https://github.com"}/${environment.GITHUB_REPOSITORY}/actions/runs/${accepted.id}`;
    return `# 🟢 Live AI Deployment Gate · already accepted

**PASS** · [Run ${accepted.id}](${url}) evaluated these exact files (git tree \`${tree}\`) with the same model, judge, reasoning effort, endpoint, identity and scope and accepted every question, so nothing was asked again. That run lists every question and answer check, and marks as unstable any question that needed more than one answer.

A changed file or setting, an acceptance older than seven days or a later evaluation that was not accepted runs the full evaluation. To evaluate this commit afresh, dispatch the **Live AI evaluation gate** workflow.
`;
}

export function gitHubReader(environment, request = fetch) {
    return async (path) => {
        const response = await request(`${environment.GITHUB_API_URL ?? "https://api.github.com"}${path}`, {
            headers: {
                accept: "application/vnd.github+json",
                authorization: `Bearer ${environment.GITHUB_TOKEN}`,
                "x-github-api-version": "2022-11-28",
            },
            signal: AbortSignal.timeout(20_000),
        });
        if (!response.ok) throw new Error(`GitHub answered ${response.status}.`);
        return response.json();
    };
}

async function candidateTree() {
    const { stdout } = await promisify(execFile)("git", ["rev-parse", "HEAD", "HEAD^{tree}"]);
    const [sha, tree] = stdout.trim().split("\n");
    if (process.env.GITHUB_SHA && sha !== process.env.GITHUB_SHA)
        throw new Error("The checked-out commit is not the candidate.");
    return { sha, tree };
}

async function main(command, record) {
    const output = resolve(process.env.EVAL_OUTPUT_DIRECTORY ?? "TestResults/live-evaluations");
    const publish = async (line) => {
        if (process.env.GITHUB_OUTPUT) await appendFile(process.env.GITHUB_OUTPUT, `${line}\n`);
    };
    if (command === "find") {
        let accepted = null;
        try {
            const { tree } = await candidateTree();
            accepted = await findAcceptedRun({
                tree, environment: process.env, repository: process.env.GITHUB_REPOSITORY, get: gitHubReader(process.env),
            });
            if (accepted) {
                await mkdir(output, { recursive: true });
                await writeFile(join(output, "summary.md"), reuseSummary(accepted, tree, process.env));
            }
        } catch (error) {
            accepted = null;
            console.log(`Could not look up an accepted evaluation (${error.message}).`);
        }
        console.log(accepted
            ? `Run ${accepted.id} accepted this exact source and configuration at ${accepted.createdAt}; its verdict is reused.`
            : "No accepted evaluation of this exact source and configuration; running the full evaluation.");
        await publish(`run=${accepted?.id ?? ""}`);
        return;
    }
    if (command === "record") {
        const { sha, tree } = await candidateTree();
        const name = artifactName(tree, process.env, record ?? "");
        const directory = resolve("TestResults/evaluation-record");
        await mkdir(directory, { recursive: true });
        await writeFile(join(directory, "record.json"), JSON.stringify({ record, sha, tree, run: process.env.GITHUB_RUN_ID ?? null }));
        await publish(`name=${name}`);
        return;
    }
    throw new Error("Use find, record started or record accepted.");
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href)
    await main(process.argv[2], process.argv[3]);
