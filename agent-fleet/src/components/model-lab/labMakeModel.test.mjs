import assert from "node:assert/strict";
import { test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

registerTsResolver();
const model = await import("./labMakeModel.ts");

const recipe = {
  goal: "tone", baseId: "owner/Middle-9B", stockModel: null, datasetId: "a", name: "support-tone", epochs: 3, maxSteps: 0,
  learningRate: 0.0002, maxSeqLength: 2048, loraRank: 16, batchSize: 2, compression: "q4_k_m", includeBaseline: true,
};
const datasets = [{ id: "a", name: "Replies", examples: 120, createdUtc: "2026-12-01T10:00:00Z" }];
const estimate = (patch = {}) => ({
  parts: [{ id: "file", place: "ssd", label: "Finished model", gb: 5.5, setting: "compression" }],
  totalGb: 10.2, cardGb: 16, verdict: "fits", minutes: 40, diskGb: 53, freeDiskGb: 400, leftOut: 0, warnings: [], ...patch,
});
const size = (weightsB) => ({ weightsB, layers: 32, width: 4096, loraWidths: 75776, contextBytesPerToken: 32768, tokensPerSecond: 1200 });
const bases = [
  { id: "owner/Middle-9B", stockModel: "middle:9b", note: "", size: size(9) },
  { id: "owner/Small-4B", stockModel: "small:4b", note: "", size: size(4) },
  { id: "owner/Tiny-1B", stockModel: "tiny:1b", note: "", size: size(1) },
];

test("a first visit and a damaged value open the guided view", () => {
  assert.equal(model.parseWay(null), "guided");
  assert.equal(model.parseWay("nonsense"), "guided");
  assert.equal(model.parseWay("workbench"), "workbench");
});

test("a stored recipe that cannot be read counts as none", () => {
  assert.equal(model.parseSavedRecipe(null), null);
  assert.equal(model.parseSavedRecipe("{broken"), null);
  assert.equal(model.parseSavedRecipe("[1]"), null);
  assert.equal(model.parseSavedRecipe('"text"'), null);
  assert.deepEqual(model.parseSavedRecipe('{"epochs":4}'), { epochs: 4 });
});

test("dragging one setting is one change, and dragging it back is none", () => {
  const four = { ...recipe, epochs: 4 };
  const five = { ...recipe, epochs: 5 };
  const first = model.recordChange(null, recipe, four, 1000);
  assert.deepEqual(first, { before: recipe, keys: ["epochs"], at: 1000 });
  const second = model.recordChange(first, four, five, 1500);
  assert.equal(second.before, recipe);
  assert.equal(model.recordChange(second, five, recipe, 1900), null);
});

test("a later change, or a change to another setting, starts anew", () => {
  const four = { ...recipe, epochs: 4 };
  const first = model.recordChange(null, recipe, four, 1000);
  assert.equal(model.recordChange(first, four, { ...four, epochs: 6 }, 9000).before, four);
  assert.equal(model.recordChange(first, four, { ...four, batchSize: 1 }, 1100).before, four);
  assert.equal(model.recordChange(first, four, { ...four }, 1100), first);
});

test("the last change is told with its value before and now", () => {
  const now = { ...recipe, maxSteps: 60 };
  const last = model.recordChange(null, recipe, now, 0);
  assert.deepEqual(model.describeChange(last, now, datasets), { title: "You changed: Stop early", from: "no limit", to: "60 steps" });
  const several = { ...recipe, epochs: 1, batchSize: 1 };
  assert.equal(model.describeChange(model.recordChange(null, recipe, several, 0), several, datasets).title, "You changed several settings");
  const goal = { ...recipe, goal: "try", epochs: 1, name: "first-try" };
  assert.deepEqual(model.describeChange(model.recordChange(null, recipe, goal, 0), goal, datasets), {
    title: "You changed: The goal", from: "answer the way we do", to: "just try it out",
  });
  const typed = { ...recipe, baseId: "owner/Other-7B", stockModel: "other:7b" };
  assert.equal(model.describeChange(model.recordChange(null, recipe, typed, 0), typed, datasets).to, "Other-7B");
});

test("no limit is the most steps, and a larger file is more", () => {
  assert.equal(model.direction("maxSteps", recipe, { ...recipe, maxSteps: 60 }), "less");
  assert.equal(model.direction("maxSteps", { ...recipe, maxSteps: 60 }, recipe), "more");
  assert.equal(model.direction("compression", recipe, { ...recipe, compression: "q8_0" }), "more");
  assert.equal(model.direction("includeBaseline", recipe, { ...recipe, includeBaseline: false }), "less");
  assert.equal(model.direction("epochs", recipe, recipe), null);
});

test("effects compare with before, and leave out a difference that rounds away", () => {
  const rows = model.effects(estimate({ totalGb: 8.1, minutes: 60, diskGb: 53.01 }), estimate());
  const byId = Object.fromEntries(rows.map((row) => [row.id, row]));
  assert.deepEqual(byId.memory, { id: "memory", label: "Graphics memory while it learns", value: "8.1 GB", note: "Less than before (10.2 GB)", better: true });
  assert.equal(byId.time.note, "More than before (about 40 min)");
  assert.equal(byId.time.better, false);
  assert.equal(byId.disk.note, null);
});

test("effects without lengths or without a change say nothing about them", () => {
  const rows = model.effects(estimate({ leftOut: null }), null);
  assert.equal(rows.some((row) => row.id === "leftOut"), false);
  assert.equal(rows.every((row) => row.note === null), true);
});

test("figures are written for people", () => {
  assert.equal(model.gbText(10.24), "10.2 GB");
  assert.equal(model.gbText(110.4), "110 GB");
  assert.equal(model.gbText(0.38), "380 MB");
  assert.equal(model.minutesText(0.4), "about 1 min");
  assert.equal(model.minutesText(150), "about 2.5 hours");
  assert.equal(model.plainNumber(0.00005), "0.00005");
  assert.equal(model.fieldNumber(100000), "100000");
  assert.equal(model.readNumber(" 0.0002 "), 0.0002);
  assert.equal(model.readNumber("1e-4"), null);
  assert.equal(model.readNumber(""), null);
});

test("a typed length moves the slider to its nearest stop", () => {
  assert.equal(model.LENGTH_STOPS[model.lengthStop(1500)], 1024);
  assert.equal(model.LENGTH_STOPS[model.lengthStop(99999)], 8192);
});

test("only changes that really make room are offered", () => {
  // The working space alone decides here: 4 GB for the model weights of the 9B, and more with length and batch.
  const estimateOf = (entry) => {
    const weights = bases.find((base) => base.id === entry.baseId).size.weightsB;
    const totalGb = weights + entry.batchSize * (entry.maxSeqLength / 1024);
    return estimate({ totalGb, verdict: totalGb > 15 ? "too-big" : totalGb > 13.5 ? "tight" : "fits" });
  };
  assert.deepEqual(model.roomFixes(recipe, bases, estimateOf), []);
  const fixes = model.roomFixes({ ...recipe, maxSeqLength: 4096 }, bases, estimateOf);
  assert.deepEqual(fixes.map((fix) => fix.patch), [{ maxSeqLength: 2048 }, { batchSize: 1 }, { baseId: "owner/Small-4B" }]);
  assert.equal(model.roomFixes({ ...recipe, maxSeqLength: 8192, batchSize: 8 }, bases, estimateOf).some((fix) => fix.patch.baseId), false);
});

test("examples made meanwhile are picked, and a deleted set is not replaced unasked", () => {
  const added = { id: "b", name: "New", examples: 60, createdUtc: "" };
  assert.equal(model.datasetAfterReload("a", datasets, [added, ...datasets]), "b");
  assert.equal(model.datasetAfterReload("a", datasets, datasets), "a");
  assert.equal(model.datasetAfterReload("a", datasets, []), "a");
  assert.equal(model.datasetAfterReload("", datasets, datasets), "a");
});

test("Start says the first thing that stands in the way", () => {
  const free = { learning: false, busyReason: null, environment: { ready: true, problem: null }, problems: {}, ready: { status: "unknown" } };
  assert.equal(model.startBlock(free), null);
  assert.equal(model.startBlock({ ...free, busyReason: "A plan is running." }), "A plan is running.");
  assert.match(model.startBlock({ ...free, learning: true, busyReason: "Training." }), /being made right now/);
  assert.match(model.startBlock({ ...free, environment: { ready: false, problem: null } }), /engine is not ready/);
  assert.equal(model.startBlock({ ...free, problems: { name: "Give it a name." } }), "Give it a name.");
  assert.match(model.startBlock({ ...free, problems: { name: "Give it a name.", datasetId: "Pick examples." } }), /^2 things/);
  assert.match(model.startBlock({ ...free, ready: { status: "checking", last: null } }), /^Checking/);
  const check = (ok, text) => ({ id: "disk", ok, text, fix: null });
  assert.equal(model.startBlock({ ...free, ready: { status: "known", readiness: { ready: true, checks: [check(true, "Fine")] } } }), null);
  assert.equal(model.startBlock({ ...free, ready: { status: "known", readiness: { ready: false, checks: [check(true, "Fine"), check(false, "The disk is full.")] } } }), "The disk is full.");
});

test("the engine is only put in front when it needs somebody", () => {
  assert.equal(model.engineState(undefined).trouble, false);
  assert.equal(model.engineState({ ready: true, problem: null }).trouble, false);
  assert.equal(model.engineState({ ready: false, problem: "x", runtime: { state: "missing" } }).text, "not installed");
  assert.equal(model.engineState({ ready: false, problem: "x" }).trouble, true);
});

test("examples that are too long are counted in a proper sentence", () => {
  const text = (leftOut) => model.lengthsText(estimate({ leftOut }), recipe, datasets[0]);
  assert.equal(text(0), "All 120 examples are short enough to be used.");
  assert.equal(text(1), "1 of 120 examples is longer than 2,048 tokens and is left out.");
  assert.equal(text(3), "3 of 120 examples are longer than 2,048 tokens and are left out.");
  assert.equal(text(null), null);
});
