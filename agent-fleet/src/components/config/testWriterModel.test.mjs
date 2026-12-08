import assert from "node:assert/strict";
import { test } from "node:test";
import {
  automaticText,
  selectedTestWriter,
  testWriterChoices,
  testWriterError,
  testWriterInEffectText,
  testWriterLabel,
  testWriterOptions,
  withTestWriter,
} from "./testWriterModel.ts";

const nodes = [
  { name: "hub", vision: false },
  { name: "worker", vision: false },
  { name: "eyes", vision: true },
];

const info = (overrides = {}) => ({
  setting: null,
  default: "auto",
  inEffect: { value: "auto", source: "default" },
  automatic: { hub: "hub", heavyNode: "big", hubAllowed: false },
  ...overrides,
});

const draft = (overrides = {}) => ({
  version: "v1",
  defaultContextLength: 8192,
  triageModel: "small",
  nodes,
  tools: {},
  mcpServers: {},
  mcpStatus: [],
  plan: null,
  testWriter: info(),
  ...overrides,
});

test("the options start with the default, then the step's own machine and each non-vision machine", () => {
  assert.deepEqual(testWriterOptions(nodes), [
    { value: "", label: "Automatic (default)" },
    { value: "step", label: "The step's own machine" },
    { value: "hub", label: "hub" },
    { value: "worker", label: "worker" },
  ]);
});

test("a different default is marked and automatic becomes an explicit choice", () => {
  assert.deepEqual(
    testWriterOptions(nodes, "step").map((option) => option.label),
    ["The step's own machine (default)", "Automatic", "hub", "worker"],
  );
  assert.deepEqual(
    testWriterOptions(nodes, "worker").map((option) => option.value),
    ["", "auto", "step", "hub"],
  );
});

test("nothing saved selects the default and choosing it saves null", () => {
  assert.equal(selectedTestWriter(draft()), "");
  assert.equal(selectedTestWriter(draft({ plan: { testWriterNode: null } })), "");
  const chosen = withTestWriter(draft(), "worker");
  assert.equal(selectedTestWriter(chosen), "worker");
  assert.deepEqual(chosen.plan, { testWriterNode: "worker" });
  assert.deepEqual(withTestWriter(chosen, "").plan, { testWriterNode: null });
});

test("a saved value outside the options is still shown, marked when no machine has that name", () => {
  const explicitAuto = testWriterChoices(draft({ plan: { testWriterNode: "auto" } }));
  assert.deepEqual(explicitAuto.at(-1), { value: "auto", label: "Automatic" });
  const gone = testWriterChoices(draft({ plan: { testWriterNode: "old" } }));
  assert.deepEqual(gone.at(-1), { value: "old", label: "old (not configured)" });
  assert.equal(testWriterChoices(draft()).length, 4);
});

test("a writer that is not a word or a non-vision machine is an error", () => {
  assert.equal(testWriterError(draft()), null);
  assert.equal(testWriterError(draft({ plan: { testWriterNode: "step" } })), null);
  assert.equal(testWriterError(draft({ plan: { testWriterNode: "worker" } })), null);
  assert.match(testWriterError(draft({ plan: { testWriterNode: "eyes" } })), /eyes is not a configured machine/);
  assert.match(testWriterError(draft({ plan: { testWriterNode: "old" } })), /pick another one or Automatic/);
});

test("automatic is described as it resolves now", () => {
  assert.match(automaticText(info()), /big writes the tests: Hub mode is Conservative/);
  assert.match(automaticText(info({ automatic: { hub: "hub", heavyNode: null, hubAllowed: false } })), /step's own machine writes the tests: Hub mode is Conservative.*no other heavy machine/);
  assert.match(automaticText(info({ automatic: { hub: "hub", heavyNode: "big", hubAllowed: true } })), /hub \(the hub\) writes the tests, because Hub mode is Aggressive.*uses big, the other heavy machine, instead/);
  assert.match(automaticText(info({ automatic: { hub: null, heavyNode: null, hubAllowed: true } })), /no hub is configured/);
  assert.match(automaticText(undefined), /the hub when hub use is allowed/);
});

test("the in-effect line names the writer and whether it is the setting or the default", () => {
  assert.equal(testWriterInEffectText(info()), "In effect now: Automatic (default).");
  assert.equal(testWriterInEffectText(info({ inEffect: { value: "step", source: "setting" } })), "In effect now: The step's own machine (this setting).");
  assert.equal(testWriterInEffectText(info({ inEffect: { value: "worker", source: "setting" } })), "In effect now: worker (this setting).");
  assert.equal(testWriterInEffectText(undefined), "Not known yet.");
  assert.equal(testWriterLabel("worker"), "worker");
});
