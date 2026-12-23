import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

registerTsResolver();
const { availableActions, confirmQuestion, fitLine, jobFor, jobLine, jobPercent, stateLine } = await import("./enginesPresentation.ts");
const { readEngineJobs, readEngines } = await import("./enginesReader.ts");
const { cancelEngineJob, startEngineJob } = await import("./enginesRequests.ts");

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
});

const engine = (overrides) => ({
  id: "ollama",
  label: "Ollama",
  state: "absent",
  version: null,
  fit: "fits",
  reason: null,
  canInstall: true,
  canUninstall: false,
  manualSteps: [],
  ...overrides,
});
const machine = (overrides) => ({ name: "worker", os: "linux", installsEnabled: true, engines: [], ...overrides });
const job = (overrides) => ({
  id: "1",
  machine: "worker",
  engine: "ollama",
  action: "install",
  state: "running",
  stage: "Downloading",
  doneBytes: null,
  totalBytes: null,
  message: null,
  ...overrides,
});

test("a row says whether the engine is installed and whether the hardware fits, with the reason", () => {
  assert.equal(stateLine(engine({})), "Not installed");
  assert.equal(stateLine(engine({ state: "installed", version: "1.2.0" })), "Installed, version 1.2.0");
  assert.equal(stateLine(engine({ state: "installed" })), "Installed, version unknown");
  assert.equal(stateLine(engine({ state: "unknown" })), "Could not tell whether it is installed");
  assert.equal(fitLine(engine({ fit: "blocked", reason: "needs 24 GB" })), "Does not fit this machine: needs 24 GB");
  assert.equal(fitLine(engine({})), "Fits this machine's hardware");
});

test("the buttons follow the backend, and there are none when installs are off", () => {
  assert.deepEqual(availableActions(machine({}), engine({})), ["install"]);
  assert.deepEqual(availableActions(machine({}), engine({ canInstall: false, canUninstall: true })), ["uninstall"]);
  assert.deepEqual(availableActions(machine({ installsEnabled: false }), engine({ canUninstall: true })), []);
});

test("the question names the engine and the machine and says that third-party software is involved", () => {
  const install = confirmQuestion(machine({}), engine({ fit: "warning", reason: "little memory" }), "install");
  assert.match(install, /Install Ollama on machine "worker"\?/);
  assert.match(install, /installs third-party software/);
  assert.match(install, /little memory/);
  assert.match(confirmQuestion(machine({}), engine({}), "uninstall"), /Uninstall Ollama from machine "worker"\?[^]*removes third-party software/);
});

test("a row shows its own running job, or else its last one", () => {
  const jobs = [job({ id: "1" }), job({ id: "2", state: "failed" }), job({ id: "3", engine: "strata" }), job({ id: "4", machine: "other" })];
  assert.equal(jobFor(jobs, "worker", "ollama").id, "1");
  assert.equal(jobFor([job({ id: "1", state: "done" }), job({ id: "2", state: "failed" })], "worker", "ollama").id, "2");
  assert.equal(jobFor(jobs, "other", "strata"), undefined);
});

test("a job line gives the stage and size while it runs, and the ending with its message", () => {
  const megabyte = 1024 * 1024;
  const running = job({ doneBytes: 50 * megabyte, totalBytes: 200 * megabyte });
  assert.equal(jobLine(running), "Downloading · 50 of 200 MB");
  assert.equal(jobPercent(running), 25);
  assert.equal(jobPercent(job({ doneBytes: 5, totalBytes: 0 })), null);
  assert.equal(jobLine(job({ stage: "" })), "Installing");
  assert.equal(jobLine(job({ state: "failed", message: "disk full" })), "Install failed: disk full");
  assert.equal(jobLine(job({ state: "cancelled", action: "uninstall" })), "Uninstall cancelled.");
});

test("the readers refuse a wrong answer and fill in missing fields without offering an action", () => {
  assert.equal(readEngines({}), null);
  const read = readEngines({ machines: [{ name: "worker", engines: [{ id: "strata", state: "new", manualSteps: "x" }] }] });
  assert.deepEqual(read.machines[0], {
    name: "worker",
    os: "",
    installsEnabled: false,
    engines: [engine({ id: "strata", label: "strata", state: "unknown", fit: "unknown", canInstall: false })],
  });
  assert.deepEqual(readEngineJobs({ error: "no" }), []);
  assert.deepEqual(readEngineJobs({ jobs: [job({}), job({ id: 7 }), job({ state: "queued" })] }), [job({})]);
});

/** Answers each request in turn and records what was sent. */
function answers(...responses) {
  const sent = [];
  globalThis.fetch = async (path, init) => {
    sent.push({ path, body: init.body && JSON.parse(init.body) });
    return responses.shift();
  };
  return sent;
}

test("a start asks for a token and then starts the job with it", async () => {
  const sent = answers(Response.json({ token: "abc" }), Response.json({ id: "1" }, { status: 202 }));
  assert.equal(await startEngineJob("worker", "ollama", "install"), null);
  const request = { machine: "worker", engine: "ollama", action: "install" };
  assert.deepEqual(sent, [
    { path: "/api/engines/confirm", body: request },
    { path: "/api/engines/jobs", body: { ...request, token: "abc" } },
  ]);
});

test("a refused confirmation starts no job and gives the backend's sentence", async () => {
  const sent = answers(Response.json({ error: "Installs are off." }, { status: 403 }));
  assert.equal(await startEngineJob("worker", "ollama", "install"), "Installs are off.");
  assert.equal(sent.length, 1);
});

test("a cancel accepts an empty answer", async () => {
  const sent = answers(new Response(null, { status: 202 }));
  assert.equal(await cancelEngineJob("job-1"), null);
  assert.deepEqual(sent, [{ path: "/api/engines/jobs/job-1/cancel", body: undefined }]);
});
