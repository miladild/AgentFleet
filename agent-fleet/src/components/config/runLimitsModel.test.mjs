import assert from "node:assert/strict";
import { test } from "node:test";
import {
  contextLengthError,
  draftLimitErrors,
  fallbackPlaceholder,
  inEffectText,
  limitError,
  machineAttemptPlaceholder,
  parseLimitInput,
  rangeHint,
  RUN_LIMIT_FIELDS,
  withLimit,
} from "./runLimitsModel.ts";

const MINUTES = { min: 5, max: 240, unit: "minutes" };

const range = (min, max, unit, fallback) => ({ min, max, default: fallback.value, unit, environmentKey: null, fallback });
const ranges = () =>
  Object.fromEntries(RUN_LIMIT_FIELDS.map((field) => [field.name, range(1, 100, "units", { value: 10, source: "default" })]));

const draft = (overrides = {}) => ({
  version: "v1",
  defaultContextLength: 8192,
  triageModel: "small",
  nodes: [{ name: "worker", url: "http://x", model: "m", purpose: "", tier: null, vision: false, fallback: true, attemptMinutes: null }],
  tools: {},
  mcpServers: {},
  mcpStatus: [],
  limits: Object.fromEntries(RUN_LIMIT_FIELDS.map((field) => [field.name, null])),
  limitRanges: ranges(),
  ...overrides,
});

test("an empty field means not set; a number is kept as typed", () => {
  assert.equal(parseLimitInput(""), null);
  assert.equal(parseLimitInput("   "), null);
  assert.equal(parseLimitInput("45"), 45);
  assert.equal(parseLimitInput(" 7 "), 7);
  assert.ok(Number.isNaN(parseLimitInput("abc")));
});

test("a value in range, or empty, has no error", () => {
  assert.equal(limitError(null, MINUTES, "Time per round", "the default"), null);
  assert.equal(limitError(undefined, MINUTES, "Time per round", "the default"), null);
  assert.equal(limitError(5, MINUTES, "Time per round", "the default"), null);
  assert.equal(limitError(240, MINUTES, "Time per round", "the default"), null);
});

test("a value out of range, not whole or not a number is named with its range", () => {
  const expected = "Time per round must be a whole number from 5 to 240 minutes, or leave it empty for the default.";
  assert.equal(limitError(4, MINUTES, "Time per round", "the default"), expected);
  assert.equal(limitError(241, MINUTES, "Time per round", "the default"), expected);
  assert.equal(limitError(30.5, MINUTES, "Time per round", "the default"), expected);
  assert.equal(limitError(Number.NaN, MINUTES, "Time per round", "the default"), expected);
});

test("the placeholder shows the value that applies when empty, and where it comes from", () => {
  assert.equal(fallbackPlaceholder({ value: 30, source: "default" }), "30 (default)");
  assert.equal(fallbackPlaceholder({ value: 45, source: "environment" }), "45 (environment)");
  assert.equal(fallbackPlaceholder(undefined), "");
  assert.equal(machineAttemptPlaceholder({ value: 30, source: "fleet" }), "30 (fleet-wide)");
  assert.equal(machineAttemptPlaceholder(undefined), "Fleet-wide");
});

test("the in-effect line and the range hint read in plain words", () => {
  assert.equal(inEffectText({ value: 60, source: "fleet" }, "minutes"), "In effect now: 60 minutes (the fleet setting).");
  assert.equal(inEffectText({ value: 3, source: "default" }, "attempts"), "In effect now: 3 attempts (default).");
  assert.equal(inEffectText({ value: 8, source: "environment" }, "hours"), "In effect now: 8 hours (environment).");
  assert.equal(inEffectText(undefined, "hours"), "Not known yet.");
  assert.equal(rangeHint(MINUTES), "5 to 240 minutes");
});

test("the draft's errors cover fleet limits and each machine's attempt time", () => {
  assert.deepEqual(draftLimitErrors(draft()), []);
  const bad = withLimit(draft(), "runHours", 500);
  assert.equal(draftLimitErrors(bad).length, 1);
  assert.match(draftLimitErrors(bad)[0], /^Run deadline must be/);
  const badNode = draft({ nodes: [{ ...draft().nodes[0], attemptMinutes: 0 }] });
  assert.match(draftLimitErrors(badNode)[0], /^Time per round on worker must be .* or leave it empty for the fleet-wide value\.$/);
  assert.deepEqual(draftLimitErrors(draft({ limitRanges: undefined })), []);
});

test("a machine's context size is checked against what the backend accepts", () => {
  assert.equal(contextLengthError(null), null);
  assert.equal(contextLengthError(2048), null);
  assert.equal(contextLengthError(1048576), null);
  assert.equal(contextLengthError(2047), "Context size must be a whole number from 2048 to 1048576 tokens, or leave it empty for no set size.");
  const bad = draft({ nodes: [{ ...draft().nodes[0], contextLength: 100 }], limitRanges: undefined });
  assert.match(draftLimitErrors(bad)[0], /^Context size on worker must be/);
});

test("setting and clearing a limit changes only that key", () => {
  const base = draft();
  const set = withLimit(base, "stepMinutes", 90);
  assert.equal(set.limits.stepMinutes, 90);
  assert.equal(set.limits.attemptMinutes, null);
  assert.equal(base.limits.stepMinutes, null);
  assert.equal(withLimit(set, "stepMinutes", null).limits.stepMinutes, null);
  const fromNothing = withLimit(draft({ limits: undefined }), "runHours", 6);
  assert.equal(fromNothing.limits.runHours, 6);
  assert.equal(fromNothing.limits.attemptsPerStep, null);
});
