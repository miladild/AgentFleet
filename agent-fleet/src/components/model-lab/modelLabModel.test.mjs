import assert from "node:assert/strict";
import { test } from "node:test";
import {
  buildCreateRequest,
  buildRows,
  changedRows,
  describeParameters,
  formatValue,
  fullVariantName,
  NO_EFFECT_LABEL,
  PLAN_LABEL,
  rowState,
  toolsBadge,
  variantNameProblem,
  elapsedText,
  labBusyReason,
} from "./modelLabModel.ts";

const settings = [
  { name: "temperature", kind: "number", affectsPlanRuns: true, note: "Plan workers use it." },
  { name: "top_k", kind: "integer", affectsPlanRuns: true, note: "Plan workers use it." },
  { name: "num_ctx", kind: "integer", affectsPlanRuns: false, note: "Fleet overrides it." },
  { name: "stop", kind: "list", affectsPlanRuns: true, note: "Plan workers use it." },
  { name: "system", kind: "text", affectsPlanRuns: false, note: "Fleet sends its own instructions." },
];

const base = {
  node: "worker-a",
  model: "qwen2.5:7b",
  system: "Be brief.",
  parameters: { temperature: 0.7, top_k: 40, num_ctx: 4096, stop: ["</s>"] },
  capabilities: ["completion", "tools"],
  settings,
};

test("a value the user types is changed only when it differs from the base", () => {
  const temperature = settings[0];
  assert.deepEqual(rowState(temperature, "0.2", 0.7), { kind: "changed", value: 0.2 });
  assert.deepEqual(rowState(temperature, "0.7", 0.7), { kind: "same" });
  assert.deepEqual(rowState(temperature, "", 0.7), { kind: "empty" });
});

test("invalid numbers and whole numbers are named as problems", () => {
  assert.equal(rowState(settings[0], "hot", 0.7).kind, "invalid");
  assert.equal(rowState(settings[1], "2.5", 40).kind, "invalid");
  assert.deepEqual(rowState(settings[1], " 50 ", 40), { kind: "changed", value: 50 });
});

test("list settings take one entry per line and ignore blank lines", () => {
  assert.deepEqual(rowState(settings[3], "User:\n\n Human: ", ["</s>"]), { kind: "changed", value: ["User:", "Human:"] });
  assert.deepEqual(rowState(settings[3], "</s>", ["</s>"]), { kind: "same" });
});

test("each row carries its base value and the plan-run badge of its setting", () => {
  const rows = buildRows(base, {});
  assert.equal(rows[0].base, "0.7");
  assert.equal(rows[3].base, "</s>");
  assert.equal(rows[4].base, "Be brief.");
  assert.equal(rows[0].badge, PLAN_LABEL);
  assert.equal(rows[2].badge, NO_EFFECT_LABEL);
  assert.equal(rows[2].reachesPlanRuns, false);
});

test("a setting the base does not set shows as not set", () => {
  assert.equal(formatValue(undefined), "Not set");
  assert.equal(formatValue([]), "Not set");
  assert.equal(buildRows({ ...base, parameters: {} }, {})[0].base, "Not set");
});

test("only the changed settings are sent, and the system prompt goes in its own field", () => {
  const rows = buildRows(base, { temperature: "0.2", top_k: "40", num_ctx: "8192", system: "Answer in French." });
  const request = buildCreateRequest({ node: "worker-a", baseModel: "qwen2.5:7b", name: " tuned ", rows });
  assert.deepEqual(request, {
    node: "worker-a",
    baseModel: "qwen2.5:7b",
    name: "tuned",
    parameters: { temperature: 0.2, num_ctx: 8192 },
    system: "Answer in French.",
  });
  assert.deepEqual(changedRows(rows).map((row) => row.setting.name), ["temperature", "num_ctx", "system"]);
});

test("no system field is sent when the system prompt is unchanged", () => {
  const rows = buildRows(base, { temperature: "0.1" });
  const request = buildCreateRequest({ node: "worker-a", baseModel: "qwen2.5:7b", name: "tuned", rows });
  assert.equal("system" in request, false);
  assert.deepEqual(request.parameters, { temperature: 0.1 });
});

test("the form cannot be sent with a bad value, a bad name or no machine", () => {
  assert.equal(buildCreateRequest({ node: "worker-a", baseModel: "m", name: "tuned", rows: buildRows(base, { temperature: "hot" }) }), null);
  assert.equal(buildCreateRequest({ node: "worker-a", baseModel: "m", name: "Bad Name", rows: buildRows(base, {}) }), null);
  assert.equal(buildCreateRequest({ node: "", baseModel: "m", name: "tuned", rows: buildRows(base, {}) }), null);
});

test("a variant name gets the lab- prefix on screen as the server adds it", () => {
  assert.equal(fullVariantName("tuned"), "lab-tuned");
  assert.equal(fullVariantName("lab-tuned:v2"), "lab-tuned:v2");
  assert.equal(variantNameProblem(""), "Enter a name for the variant.");
  assert.equal(variantNameProblem("tuned-2.1_a"), null);
  assert.notEqual(variantNameProblem("Tuned"), null);
  assert.notEqual(variantNameProblem("tuned name"), null);
});

test("stored parameters are listed as name and value, and tools support has its own badge", () => {
  assert.deepEqual(describeParameters({ temperature: 0.2, stop: ["</s>", "User:"] }), ["temperature 0.2", "stop </s>, User:"]);
  assert.equal(toolsBadge(true).text, "Tools supported");
  assert.equal(toolsBadge(false).text, "No tools");
});

test("elapsed time reads as seconds, minutes or hours, and is missing without a number", () => {
  assert.equal(elapsedText(0), "0 s");
  assert.equal(elapsedText(45.9), "45 s");
  assert.equal(elapsedText(125), "2 min 5 s");
  assert.equal(elapsedText(3780), "1 h 3 min");
  assert.equal(elapsedText(null), null);
  assert.equal(elapsedText(undefined), null);
  assert.equal(elapsedText(-1), null);
  assert.equal(elapsedText(Number.NaN), null);
});

test("the busy reason shows only while the lab is busy, with a fallback when the reason is blank", () => {
  assert.equal(labBusyReason(null), null);
  assert.equal(labBusyReason({ busy: false, reason: null }), null);
  assert.equal(labBusyReason({ busy: true, reason: "A comparison is running." }), "A comparison is running.");
  assert.equal(labBusyReason({ busy: true, reason: "  " }), "The lab is busy with another job.");
  assert.equal(labBusyReason({ busy: true, reason: null }), "The lab is busy with another job.");
});
