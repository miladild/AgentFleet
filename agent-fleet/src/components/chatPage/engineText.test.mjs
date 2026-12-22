import assert from "node:assert/strict";
import { test } from "node:test";
import { engineText } from "./engineText.ts";

const loaded = { activity: "idle", running: 0, waiting: 0, gpuFreeMiB: 14249, gpuTotalMiB: 16376, contextLimit: 500000, readAtUtc: "2026-12-22T09:00:00Z" };

test("an unloaded model says the first answer waits while it loads", () => {
  const unloaded = { activity: "unloaded", running: 0, waiting: 0, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: null };
  assert.equal(engineText(unloaded), "Model not loaded: the first answer waits while it loads.");
});

test("a model that is loading says so", () => {
  assert.equal(engineText({ activity: "loading", running: 0, waiting: 0, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: null }), "Loading its model.");
});

test("a loaded model with nothing to do says it is loaded", () => {
  assert.equal(engineText({ activity: "idle", running: 0, waiting: 0, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: null }), "Model loaded.");
});

test("a busy engine names how many requests run and wait", () => {
  assert.equal(engineText({ activity: "busy", running: 1, waiting: 2 }), "Answering: 1 running, 2 waiting.");
});

test("a busy engine with none waiting does not mention waiting", () => {
  assert.equal(engineText({ activity: "busy", running: 1, waiting: 0 }), "Answering: 1 running.");
  assert.equal(engineText({ activity: "busy", running: 1, waiting: null }), "Answering: 1 running.");
  assert.equal(engineText({ activity: "busy", running: 1 }), "Answering: 1 running.");
});

test("a busy engine that does not say how many run still says it is answering", () => {
  assert.equal(engineText({ activity: "busy", running: null, waiting: null }), "Answering a request.");
  assert.equal(engineText({ activity: "busy", running: null, waiting: 3 }), "Answering: 3 waiting.");
});

test("graphics memory and the context limit are added when known", () => {
  assert.equal(engineText(loaded), "Model loaded. Graphics memory free: 13.9 of 16.0 GB. Context up to 500,000 tokens.");
  assert.equal(engineText({ ...loaded, activity: "busy", running: 1, waiting: 1 }), "Answering: 1 running, 1 waiting. Graphics memory free: 13.9 of 16.0 GB. Context up to 500,000 tokens.");
});

test("the context limit is given alone while no model is loaded, as there is no graphics memory figure then", () => {
  const unloaded = { activity: "unloaded", running: 0, waiting: 0, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: 500000 };
  assert.equal(engineText(unloaded), "Model not loaded: the first answer waits while it loads. Context up to 500,000 tokens.");
});

test("graphics memory is left out when the total is zero or either figure is missing", () => {
  assert.equal(engineText({ ...loaded, gpuTotalMiB: 0, contextLimit: null }), "Model loaded.");
  assert.equal(engineText({ ...loaded, gpuFreeMiB: null, contextLimit: null }), "Model loaded.");
  assert.equal(engineText({ ...loaded, gpuTotalMiB: null, contextLimit: null }), "Model loaded.");
});

test("a context limit of zero or one that is not a number is left out", () => {
  assert.equal(engineText({ ...loaded, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: 0 }), "Model loaded.");
  assert.equal(engineText({ ...loaded, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: Number.NaN }), "Model loaded.");
});

test("an unknown or missing state shows nothing", () => {
  assert.equal(engineText({ activity: "unknown", running: null, waiting: null, gpuFreeMiB: null, gpuTotalMiB: null, contextLimit: null }), null);
  assert.equal(engineText({ activity: "something-new" }), null);
  assert.equal(engineText(null), null);
  assert.equal(engineText(undefined), null);
});
