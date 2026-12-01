import assert from "node:assert/strict";
import { test } from "node:test";
import { readJobs, readReport } from "./ollamaVersionsReader.ts";

test("an answer without a machines list is refused", () => {
  assert.equal(readReport(null), null);
  assert.equal(readReport({ machines: "none" }), null);
});

test("a machine with a wrong-typed list still shows, with empty lists", () => {
  const report = readReport({
    machines: [{ url: "http://a", nodes: "worker", manualSteps: [{ platform: "linux", commands: ["ls", 3] }] }, "not a machine"],
    latest: null,
    planRunning: true,
  });
  assert.equal(report.machines.length, 1);
  assert.equal(report.machines[0].url, "http://a");
  assert.deepEqual(report.machines[0].nodes, []);
  assert.deepEqual(report.machines[0].manualSteps[0].commands, ["ls"]);
  assert.equal(report.latest, null);
  assert.equal(report.planRunning, true);
  assert.equal(report.updateRunning, false);
});

test("a machine without a URL gets an empty one", () => {
  const report = readReport({ machines: [{ nodes: [] }] });
  assert.equal(report.machines[0].url, "");
  assert.deepEqual(report.machines[0].manualSteps, []);
});

test("update jobs that are not a list, or lack a URL or state, are dropped", () => {
  assert.deepEqual(readJobs({ url: "x" }), []);
  const jobs = readJobs([{ url: "http://a", state: "running", nodes: "x" }, { url: "http://b" }]);
  assert.equal(jobs.length, 1);
  assert.deepEqual(jobs[0].nodes, []);
  assert.equal(jobs[0].status, "");
});
