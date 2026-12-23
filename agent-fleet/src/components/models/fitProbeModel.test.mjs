import assert from "node:assert/strict";
import { test } from "node:test";
import { fitJobProgress, fitModelChanged, fitRemainingMinutes, fitUnavailableReason } from "./fitProbeModel.ts";

const runningJob = {
  id: "job-1",
  node: "worker-a",
  model: "model-x",
  state: "running",
  currentContext: 24576,
  results: [{ context: 12288 }, { context: 16384 }],
  recommendation: { context: null, doesNotFullyFit: false, reason: "" },
  startedAtUtc: "2026-10-05T00:00:00Z",
  finishedAtUtc: null,
  reason: null,
};

test("a vision machine or an OpenAI-style API has no context fit", () => {
  assert.equal(fitUnavailableReason({ vision: true, api: null }), "Context fit is not available for a vision machine.");
  assert.equal(fitUnavailableReason({ vision: false, api: "OpenAI" }), "Context fit is not available for this machine's API.");
  assert.equal(fitUnavailableReason({ vision: false, api: "magnitude" }), "Context fit is not available for this machine's API.");
  assert.equal(fitUnavailableReason({ vision: false, api: "strata" }), "Context fit is not available for this machine's API.");
  assert.equal(fitUnavailableReason({ vision: false, api: "junie" }), "Context fit is not available for this machine's API.");
  assert.equal(fitUnavailableReason({ vision: false, api: "ollama" }), null);
});

test("the model is changed only when a measurement exists for another model", () => {
  assert.equal(fitModelChanged(null, "model-x"), false);
  assert.equal(fitModelChanged({ model: "model-y" }, "model-x"), true);
  assert.equal(fitModelChanged({ model: "model-x" }, "model-x"), false);
});

test("remaining time is unknown without a running job that has finished a size", () => {
  assert.equal(fitRemainingMinutes(null, Date.now()), "unknown");
  assert.equal(fitRemainingMinutes({ ...runningJob, results: [] }, Date.now()), "unknown");
  assert.equal(fitRemainingMinutes({ ...runningJob, state: "done" }, Date.now()), "unknown");
});

test("remaining time extrapolates from the average time per finished size", () => {
  const now = Date.parse("2026-10-05T00:04:00Z");
  // Four minutes for two sizes is two minutes each; two sizes are left, so four minutes remain.
  assert.equal(fitRemainingMinutes(runningJob, now), "4");
});

test("progress shows the current size's position and the finished count", () => {
  const now = Date.parse("2026-10-05T00:04:00Z");
  assert.deepEqual(fitJobProgress(runningJob, now), { progress: 2, position: 3, remaining: "4" });
  assert.deepEqual(fitJobProgress(null, now), { progress: 0, position: 1, remaining: "unknown" });
});
