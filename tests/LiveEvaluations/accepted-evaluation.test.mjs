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
        assert.notEqual(artifactName(tree, { ...configuration, [setting]: "changed" }), name, setting);
    assert.throws(() => artifactName(tree, { ...configuration, EVAL_JUDGE_MODEL: " " }), /EVAL_JUDGE_MODEL/);
    assert.throws(() => artifactName("HEAD", configuration), /git tree/);
    assert.equal(artifactName(tree, configuration, "rejected"), name.replace("accepted", "rejected"));
    assert.throws(() => artifactName(tree, configuration, "skipped"), /accepted or a rejected/);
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

test("expired, renamed and untrusted acceptances are skipped", async () => {
    const name = artifactName(tree, configuration);
    const artifact = (id, overrides = {}) => ({ name, expired: false, created_at: "2026-12-26T00:00:00Z", workflow_run: { id }, ...overrides });
    const runs = { 3: trusted({ event: "pull_request" }), 4: trusted() };
    const asked = [];
    const get = async (path) => {
        asked.push(path);
        if (path.includes("name=rejected")) return { artifacts: [] };
        if (path.includes("/artifacts?"))
            return { artifacts: [artifact(1, { expired: true }), artifact(2, { name: `${name}0` }), artifact(3), artifact(4)] };
        return runs[path.split("/").at(-1)];
    };
    assert.deepEqual(await findAcceptedRun({ tree, environment: configuration, repository, get }), { id: 4, createdAt: "2026-12-26T00:00:00Z" });
    assert.deepEqual(asked.slice(1, 3), [3, 4].map((id) => `/repos/${repository}/actions/runs/${id}`));
    delete runs[4];
    assert.equal(await findAcceptedRun({ tree, environment: configuration, repository, get }), null);
});

test("a newer trusted rejection of the same source overrules its acceptance", async () => {
    const artifact = (verdict, id, day) => ({
        name: artifactName(tree, configuration, verdict), expired: false, created_at: `2026-12-${day}T00:00:00Z`, workflow_run: { id },
    });
    const find = (accepted, rejected, runs = {}) => findAcceptedRun({
        tree, environment: configuration, repository,
        get: async (path) => path.includes("name=accepted") ? { artifacts: accepted }
            : path.includes("name=rejected") ? { artifacts: rejected }
                : runs[path.split("/").at(-1)] ?? trusted(),
    });
    const accepted = artifact("accepted", 1, 24);
    assert.equal((await find([accepted], [artifact("rejected", 2, 23)]))?.id, 1, "accepted again after the rejection");
    assert.equal(await find([accepted], [artifact("rejected", 2, 25)]), null);
    assert.equal((await find([accepted], [artifact("rejected", 2, 25)], { 2: trusted({ event: "pull_request" }) }))?.id, 1);
});

test("the lookup publishes the accepting run, and asks for a full evaluation on any doubt", async () => {
    const { stdout } = await run("git", ["rev-parse", "HEAD", "HEAD^{tree}"], { cwd: root });
    const [head, headTree] = stdout.trim().split("\n");
    const name = artifactName(headTree, configuration);
    let status = 200;
    const server = createServer((request, response) => {
        response.writeHead(status, { "content-type": "application/json" });
        response.end(JSON.stringify(request.url.includes("name=rejected") ? { artifacts: [] } : request.url.includes("/artifacts?")
            ? { artifacts: [{ name, expired: false, created_at: "2026-12-26T00:00:00Z", workflow_run: { id: 77 } }] }
            : trusted({ head_commit: { tree_id: headTree } })));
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
        assert.match(await readFile(join(directory, "accepted", "summary.md"), "utf8"), /already accepted[\s\S]*actions\/runs\/77/);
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

test("the gate skips its questions only for an acceptance found for its callers, and records every full evaluation's verdict", async () => {
    const workflow = await readFile(new URL("../../.github/workflows/live-evaluations.yml", import.meta.url), "utf8");
    const step = (name) => {
        const start = workflow.indexOf(`- name: ${name}`);
        assert.notEqual(start, -1, name);
        const next = workflow.indexOf("\n      - ", start);
        return workflow.slice(start, next === -1 ? undefined : next);
    };
    assert.match(step("Look for an accepted evaluation"), /id: reuse\n\s+if: \$\{\{ !contains\(github\.workflow_ref, '\/live-evaluations\.yml@'\) \}\}/);
    assert.match(step("Execute every live question"), /if: steps\.reuse\.outputs\.run == ''\n/);
    assert.match(step("Execute every live question"), /id: suite\n/);
    // A reused acceptance skips the suite, so it is never recorded again; anything but a pass is recorded as a rejection.
    const record = step("Record this evaluation's verdict");
    assert.match(record, /id: record\n\s+if: \$\{\{ !cancelled\(\) && \(steps\.suite\.outcome == 'success' \|\| steps\.suite\.outcome == 'failure'\) \}\}\n/);
    assert.match(record, /record \$\{\{ job\.status == 'success' && 'accepted' \|\| 'rejected' \}\}\n/);
    assert.match(step("Keep the verdict"), /if: \$\{\{ !cancelled\(\) && steps\.record\.outcome == 'success' \}\}\n/);
    // The deployment jobs read the evaluated contract from this step in both cases, for this run's own commit.
    assert.match(step("Export successfully evaluated model contract"), /id: accepted\n\s+if: success\(\)\n/);
    for (const name of ["main", "feature"]) {
        const caller = await readFile(new URL(`../../.github/workflows/${name}.yml`, import.meta.url), "utf8");
        assert.match(caller, /permissions:\n      actions: read\n      contents: read\n      id-token: write\n    uses: \.\/\.github\/workflows\/live-evaluations\.yml/);
    }
});
