import assert from "node:assert/strict";
import { execFile } from "node:child_process";
import { createServer } from "node:http";
import { mkdtemp, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { CONFIGURATION, artifactName, findAcceptedRun, isTrustedRun } from "./accepted-evaluation.mjs";

const run = promisify(execFile);
const root = fileURLToPath(new URL("../../", import.meta.url));
const script = fileURLToPath(new URL("./accepted-evaluation.mjs", import.meta.url));
const repository = "example/finops";
const tree = "a".repeat(40);
const configuration = Object.fromEntries(CONFIGURATION.map((name) => [name, `value of ${name}`]));
const trusted = (overrides = {}) => ({
    event: "workflow_dispatch",
    path: ".github/workflows/feature.yml",
    head_commit: { tree_id: tree },
    repository: { full_name: repository },
    head_repository: { full_name: repository },
    ...overrides,
});

test("an acceptance is named after the exact tree and every evaluation setting, without disclosing a setting", () => {
    const name = artifactName(tree, configuration);
    assert.match(name, new RegExp(`^accepted-evaluation-${tree}-[a-f0-9]{64}$`));
    assert.equal(artifactName(tree, { ...configuration, UNRELATED: "x" }), name);
    assert.notEqual(artifactName("b".repeat(40), configuration), name);
    for (const setting of CONFIGURATION)
        for (const value of ["changed", `${configuration[setting]} `])
            assert.notEqual(artifactName(tree, { ...configuration, [setting]: value }), name, setting);
    assert.throws(() => artifactName(tree, { ...configuration, EVAL_JUDGE_MODEL: " " }), /EVAL_JUDGE_MODEL/);
    assert.throws(() => artifactName("HEAD", configuration), /git tree/);
    assert.equal(artifactName(tree, configuration, "started"), name.replace("accepted", "started"));
    assert.throws(() => artifactName(tree, configuration, "skipped"), /started or an accepted/);
});

test("only a gate run of this repository on the same tree is believed", () => {
    assert.equal(isTrustedRun(trusted(), tree, repository), true);
    assert.equal(isTrustedRun(trusted({ event: "push", path: ".github/workflows/main.yml@refs/heads/main" }), tree, repository), true);
    for (const [reason, overrides] of Object.entries({
        "a pull request can upload any artifact": { event: "pull_request" },
        "a fork": { head_repository: { full_name: "someone/finops" } },
        "another workflow": { path: ".github/workflows/ai-quality-report.yml" },
        "a workflow from another commit": { head_commit: { tree_id: "b".repeat(40) } },
        "an unknown commit": { head_commit: null },
    }))
        assert.equal(isTrustedRun(trusted(overrides), tree, repository), false, reason);
    assert.equal(isTrustedRun(undefined, tree, repository), false);
});

const recorded = (record, id, time, overrides = {}) => ({
    name: artifactName(tree, configuration, record), expired: false, created_at: `2026-12-24T${time}:00Z`, workflow_run: { id }, ...overrides,
});
const listing = (artifacts, total = artifacts.length) => ({ total_count: total, artifacts });
// Answers the lookup from the recorded artifacts; a run without an entry in `runs` is one of this repository's own gate runs.
const lookup = (accepted, started, runs = {}, asked = []) => findAcceptedRun({
    tree, environment: configuration, repository,
    get: async (path) => {
        asked.push(path);
        const answer = (list) => Array.isArray(list) ? listing(list) : list;
        if (path.includes("name=accepted")) return answer(accepted);
        if (path.includes("name=started")) return answer(started);
        const id = path.split("/").at(-1);
        return Object.hasOwn(runs, id) ? runs[id] : trusted();
    },
});

test("expired, renamed and untrusted acceptances are skipped", async () => {
    const accepted = [
        recorded("accepted", 1, "10:00", { expired: true }),
        recorded("accepted", 2, "10:00", { name: `${artifactName(tree, configuration)}0` }),
        recorded("accepted", 3, "10:00"),
        recorded("accepted", 4, "10:00"),
    ];
    const started = [recorded("started", 4, "09:00")];
    const pullRequest = trusted({ event: "pull_request" });
    const asked = [];
    assert.deepEqual(await lookup(accepted, started, { 3: pullRequest }, asked), { id: 4, createdAt: "2026-12-24T10:00:00Z" });
    assert.deepEqual(asked.slice(1, 3), [3, 4].map((id) => `/repos/${repository}/actions/runs/${id}`));
    assert.equal(await lookup(accepted, started, { 3: pullRequest, 4: undefined }), null);
});

test("an evaluation that started after the acceptance overrules it, even when it never reported a verdict", async () => {
    const accepted = [recorded("accepted", 1, "10:00")];
    const own = recorded("started", 1, "09:00");
    assert.equal((await lookup(accepted, [own]))?.id, 1);
    assert.equal((await lookup(accepted, [recorded("started", 2, "08:00"), own]))?.id, 1, "accepted after an earlier rejection");
    assert.equal(await lookup(accepted, [own, recorded("started", 2, "11:00")]), null);
    assert.equal(await lookup(accepted, [own, recorded("started", 1, "11:00")]), null, "a later attempt of the same run");
    assert.equal(await lookup(accepted, []), null, "an acceptance whose start is unknown");
    assert.equal(await lookup(accepted, [recorded("started", 2, "08:00")]), null, "only another run's start is known");
    assert.equal((await lookup(accepted, [own, recorded("started", 2, "11:00")], { 2: trusted({ event: "pull_request" }) }))?.id, 1);
});

test("a list that does not show every record is never used, because the missing one may overrule the acceptance", async () => {
    const accepted = [recorded("accepted", 1, "10:00")];
    const started = [recorded("started", 1, "09:00")];
    await assert.rejects(lookup(accepted, listing(started, 101)), /incomplete/);
    await assert.rejects(lookup(listing(accepted, 101), started), /incomplete/);
    await assert.rejects(lookup(accepted, {}), /incomplete/);
});

test("the lookup publishes the accepting run, and asks for a full evaluation on any doubt", async () => {
    const { stdout } = await run("git", ["rev-parse", "HEAD", "HEAD^{tree}"], { cwd: root });
    const [head, headTree] = stdout.trim().split("\n");
    const name = artifactName(headTree, configuration);
    let status = 200;
    const server = createServer((request, response) => {
        response.writeHead(status, { "content-type": "application/json" });
        const asked = new URL(request.url, "http://localhost").searchParams.get("name");
        const known = [name, artifactName(headTree, configuration, "started")].includes(asked)
            ? [{ name: asked, expired: false, created_at: "2026-12-26T00:00:00Z", workflow_run: { id: 77 } }] : [];
        response.end(JSON.stringify(request.url.includes("/artifacts?")
            ? listing(known) : trusted({ head_commit: { tree_id: headTree } })));
    });
    await new Promise((done) => server.listen(0, "127.0.0.1", done));
    const directory = await mkdtemp(join(tmpdir(), "finops-accepted-"));
    const find = async (label, overrides = {}) => {
        const output = join(directory, `${label}.txt`);
        await run(process.execPath, [script, "find"], {
            cwd: root,
            env: {
                PATH: process.env.PATH,
                // git reads safe.directory from the home directory, which CI needs for a checkout another user owns.
                HOME: process.env.HOME,
                SystemRoot: process.env.SystemRoot,
                ...configuration,
                GITHUB_API_URL: `http://127.0.0.1:${server.address().port}`,
                GITHUB_REPOSITORY: repository,
                GITHUB_SHA: head,
                GITHUB_TOKEN: "synthetic",
                GITHUB_OUTPUT: output,
                EVAL_OUTPUT_DIRECTORY: join(directory, label),
                ...overrides,
            },
        });
        return readFile(output, "utf8");
    };
    try {
        assert.equal(await find("accepted"), "run=77\n");
        assert.match(await readFile(join(directory, "accepted", "summary.md"), "utf8"), /already accepted[\s\S]*actions\/runs\/77[\s\S]*unstable any question that needed more than one answer/);
        assert.equal(await find("other-commit", { GITHUB_SHA: "c".repeat(40) }), "run=\n");
        assert.equal(await find("other-model", { EVAL_MODEL: "another" }), "run=\n");
        assert.equal(await find("unconfigured", { EVAL_MODEL: "" }), "run=\n");
        status = 503;
        assert.equal(await find("api-down"), "run=\n");
    } finally {
        server.close();
        await rm(directory, { recursive: true, force: true });
    }
});

test("the gate skips its questions only for an acceptance found for its callers, and records every full evaluation before its first question", async () => {
    const workflow = await readFile(new URL("../../.github/workflows/live-evaluations.yml", import.meta.url), "utf8");
    const step = (name) => {
        const start = workflow.indexOf(`- name: ${name}`);
        assert.notEqual(start, -1, name);
        const next = workflow.indexOf("\n      - ", start);
        return workflow.slice(start, next === -1 ? undefined : next);
    };
    assert.match(step("Look for an accepted evaluation"), /id: reuse\n\s+if: \$\{\{ !contains\(github\.workflow_ref, '\/live-evaluations\.yml@'\) \}\}/);
    assert.match(step("Execute every live question"), /if: steps\.reuse\.outputs\.run == ''\n/);
    // Recorded before the first question, so an evaluation that cannot report its verdict still overrules an older acceptance.
    assert.match(step("Name the start of this evaluation"), /id: started\n\s+if: steps\.reuse\.outputs\.run == ''\n\s+run: .* record started\n/);
    const marker = step("Record that this evaluation started");
    assert.match(marker, /if: steps\.reuse\.outputs\.run == ''\n[\s\S]*name: \$\{\{ steps\.started\.outputs\.name \}\}/);
    assert.ok(workflow.indexOf(marker) < workflow.indexOf(step("Execute every live question")));
    // A reused acceptance is never recorded again, and only a job without a failed step records one.
    const accepted = /if: \$\{\{ success\(\) && steps\.reuse\.outputs\.run == '' \}\}\n/;
    assert.match(step("Name this acceptance"), accepted);
    assert.match(step("Name this acceptance"), /id: acceptance\n[\s\S]* record accepted\n/);
    assert.match(step("Keep the acceptance"), accepted);
    assert.match(step("Keep the acceptance"), /name: \$\{\{ steps\.acceptance\.outputs\.name \}\}/);
    assert.ok(workflow.indexOf("record accepted") > workflow.indexOf("node tests/LiveEvaluations/suite.mjs"));
    // The deployment jobs read the evaluated contract from this step in both cases, for this run's own commit.
    assert.match(step("Export successfully evaluated model contract"), /id: accepted\n\s+if: success\(\)\n/);
    for (const name of ["main", "feature"]) {
        const caller = await readFile(new URL(`../../.github/workflows/${name}.yml`, import.meta.url), "utf8");
        assert.match(caller, /permissions:\n      actions: read\n      contents: read\n      id-token: write\n    uses: \.\/\.github\/workflows\/live-evaluations\.yml/);
    }
});
