import assert from "node:assert/strict";
import { test } from "node:test";
import { comparePreset, isAddingKept, notAddedNote, progressFraction, versionsText } from "./trainingModel.ts";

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

test("a finished model that is not in Ollama yet is named, with the reason", () => {
  const one = notAddedNote({ status: "done", notAdded: ["lab-tone"], error: "Ollama could not list its models." });
  assert.equal(one.title, "The model is finished, but not in Ollama yet");
  assert.equal(one.text, "The file of lab-tone is kept on this computer. Ollama did not take it: Ollama could not list its models.");
  const two = notAddedNote({ status: "failed", notAdded: ["lab-tone-base", "lab-tone"], error: "The disk was full." });
  assert.equal(two.title, "The models are finished, but not in Ollama yet");
  assert.equal(two.text, "The files of lab-tone-base and lab-tone are kept on this computer.");
});

test("a job without a kept model, a running one and one of an older backend have no such note", () => {
  assert.equal(notAddedNote({ status: "done", notAdded: [], error: null }), null);
  assert.equal(notAddedNote({ status: "done", error: null }), null);
  assert.equal(notAddedNote({ status: "running", notAdded: ["lab-tone-base"], error: null }), null);
});

test("a job that ended before and runs again is only adding its model", () => {
  assert.equal(isAddingKept({ status: "running", finishedUtc: "2026-12-14T10:00:00Z" }), true);
  assert.equal(isAddingKept({ status: "running", finishedUtc: null }), false);
  assert.equal(isAddingKept({ status: "done", finishedUtc: "2026-12-14T10:00:00Z" }), false);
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
