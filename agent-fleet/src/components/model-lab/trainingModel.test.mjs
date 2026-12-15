import assert from "node:assert/strict";
import { test } from "node:test";
import {
  buildTrainingRequest,
  comparePreset,
  defaultForm,
  parseDecimal,
  parseWhole,
  progressFraction,
  stepText,
  trainingProblems,
  versionsText,
} from "./trainingModel.ts";

const bases = [
  { id: "qwen2.5-7b-base", stockModel: "qwen2.5:7b", note: "Fits on the 8 GB card." },
  { id: "llama3.1-8b-base", stockModel: "llama3.1:8b", note: "Uses tools." },
];
const datasets = [{ id: "a".repeat(32), name: "Helpful answers", examples: 1200, createdUtc: "2026-12-01T10:00:00Z" }];

function readyForm(overrides = {}) {
  return { ...defaultForm(bases, datasets), name: "tuned-one", ...overrides };
}

test("the form starts from the first base, the first dataset and the server defaults", () => {
  const form = defaultForm(bases, datasets);
  assert.equal(form.baseId, "qwen2.5-7b-base");
  assert.equal(form.datasetId, datasets[0].id);
  assert.equal(form.epochs, "3");
  assert.equal(form.maxSteps, "0");
  assert.equal(form.maxSeqLength, "2048");
  assert.equal(form.includeBaseline, true);
});

test("whole numbers must be digits inside the range", () => {
  assert.equal(parseWhole(" 10 ", 1, 10), 10);
  assert.equal(parseWhole("0", 1, 10), null);
  assert.equal(parseWhole("11", 1, 10), null);
  assert.equal(parseWhole("2.5", 1, 10), null);
  assert.equal(parseWhole("-1", 0, 100), null);
  assert.equal(parseWhole("", 0, 100), null);
});

test("the learning rate is a decimal above 0 and at most 1", () => {
  assert.equal(parseDecimal("0.0002", 0, 1), 0.0002);
  assert.equal(parseDecimal(".5", 0, 1), 0.5);
  assert.equal(parseDecimal("1", 0, 1), 1);
  assert.equal(parseDecimal("0", 0, 1), null);
  assert.equal(parseDecimal("1.01", 0, 1), null);
  assert.equal(parseDecimal("1e-4", 0, 1), null);
});

test("a complete form has no problems and becomes a request with the picked base's stock model", () => {
  const form = readyForm({ epochs: "5", maxSteps: "300", learningRate: "0.0001", maxSeqLength: "1024", includeBaseline: false });
  assert.deepEqual(trainingProblems(form, bases, datasets), {});
  assert.deepEqual(buildTrainingRequest(form, bases, datasets), {
    baseModel: "qwen2.5-7b-base",
    stockModel: "qwen2.5:7b",
    datasetId: datasets[0].id,
    name: "tuned-one",
    epochs: 5,
    maxSteps: 300,
    learningRate: 0.0001,
    maxSeqLength: 1024,
    includeBaseline: false,
  });
});

test("a typed base model needs its stock model too, and both are trimmed", () => {
  const empty = readyForm({ useCustomBase: true, customBase: " ", customStock: "" });
  const problems = trainingProblems(empty, bases, datasets);
  assert.ok(problems.base);
  assert.ok(problems.customStock);
  assert.equal(buildTrainingRequest(empty, bases, datasets), null);

  const typed = readyForm({ useCustomBase: true, customBase: " my-base ", customStock: " phi4:14b " });
  const request = buildTrainingRequest(typed, bases, datasets);
  assert.equal(request.baseModel, "my-base");
  assert.equal(request.stockModel, "phi4:14b");
});

test("out-of-range advanced values name their field and block the request", () => {
  const form = readyForm({ epochs: "11", maxSteps: "100001", learningRate: "2", maxSeqLength: "128" });
  const problems = trainingProblems(form, bases, datasets);
  assert.deepEqual(Object.keys(problems).sort(), ["epochs", "learningRate", "maxSeqLength", "maxSteps"]);
  assert.equal(buildTrainingRequest(form, bases, datasets), null);
});

test("a job name needs a letter or digit first and only plain characters after", () => {
  assert.ok(trainingProblems(readyForm({ name: "  " }), bases, datasets).name);
  assert.ok(trainingProblems(readyForm({ name: "-start" }), bases, datasets).name);
  assert.ok(trainingProblems(readyForm({ name: "a/b" }), bases, datasets).name);
  assert.ok(trainingProblems(readyForm({ name: "x".repeat(61) }), bases, datasets).name);
  assert.equal(trainingProblems(readyForm({ name: "x".repeat(60) }), bases, datasets).name, undefined);
});

test("a dataset must be one of the listed datasets", () => {
  assert.ok(trainingProblems(readyForm({ datasetId: "" }), bases, datasets).dataset);
});

test("the progress fraction is unknown without a total and stays between 0 and 1", () => {
  assert.equal(progressFraction({ step: 5, totalSteps: 0 }), null);
  assert.equal(progressFraction({ step: 50, totalSteps: 200 }), 0.25);
  assert.equal(progressFraction({ step: 300, totalSteps: 200 }), 1);
  assert.equal(stepText({ step: 40, totalSteps: 200 }), "Step 40 of 200");
  assert.equal(stepText({ step: 40, totalSteps: 0 }), "Step 40");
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
