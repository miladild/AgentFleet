import assert from "node:assert/strict";
import { test } from "node:test";
import { comparePreset, progressFraction, versionsText } from "./trainingModel.ts";

test("the progress fraction is unknown without a total and stays between 0 and 1", () => {
  assert.equal(progressFraction({ step: 5, totalSteps: 0 }), null);
  assert.equal(progressFraction({ step: 50, totalSteps: 200 }), 0.25);
  assert.equal(progressFraction({ step: 300, totalSteps: 200 }), 1);
});

test("a finished job with both models can be compared with its base, and nothing else can", () => {
  const job = {
    status: "done",
    models: [
      { kind: "baseline", name: "lab-qwen-base", toolsSupported: true },
      { kind: "trained", name: "lab-qwen-tuned", toolsSupported: true },
    ],
  };
  assert.deepEqual(comparePreset(job), { baseline: "lab-qwen-base", candidate: "lab-qwen-tuned" });
  assert.equal(comparePreset({ ...job, status: "failed" }), null);
  assert.equal(comparePreset({ ...job, models: [job.models[1]] }), null);
});

test("versions read as one line, and nothing shows when none are reported", () => {
  assert.equal(versionsText({ torch: "2.4", peft: "0.12" }), "torch 2.4, peft 0.12");
  assert.equal(versionsText("torch 2.4"), "torch 2.4");
  assert.equal(versionsText({ unsloth: "2026.12.6", torch: null, llamaCpp: "b13258" }), "unsloth 2026.12.6, llamaCpp b13258");
  assert.equal(versionsText({ unsloth: null, torch: null }), null);
  assert.equal(versionsText(" "), null);
  assert.equal(versionsText({}), null);
  assert.equal(versionsText(null), null);
  assert.equal(versionsText(undefined), null);
});
