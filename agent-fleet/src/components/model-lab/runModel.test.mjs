import assert from "node:assert/strict";
import { test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

registerTsResolver();
const {
  aboutTime,
  addReading,
  endedWhere,
  failureTitle,
  freeName,
  leftOutText,
  lossMeaning,
  lossPoints,
  lossTicks,
  lossTrend,
  partText,
  reuseRecipe,
  secondsLeft,
  settingChanges,
  settingValue,
  trailOf,
} = await import("./runModel.ts");
const { NAME_SHAPE } = await import("./recipeSettings.ts");

const SETTINGS = {
  epochs: 3, maxSteps: 0, learningRate: 0.0002, maxSeqLength: 2048, loraRank: 16, batchSize: 2, compression: "q4_k_m", includeBaseline: true,
};
const job = (overrides = {}) => ({
  id: "1", name: "my-tone", baseModel: "base-7b", stockModel: "stock:7b", datasetId: "d1", status: "failed", stage: "training",
  step: 12, totalSteps: 120, loss: 1, error: "x", createdUtc: "", finishedUtc: null, models: [], settings: SETTINGS, ...overrides,
});
const curve = (values) => values.map((loss, index) => ({ step: index + 1, loss }));
const states = (trail) => trail.map((step) => `${step.stage}:${step.state}`);

test("the untouched copy has a trail without learning and saving", () => {
  assert.deepEqual(states(trailOf({ stage: "exporting", run: { kind: "baseline", number: 1, count: 2 } })), [
    "starting:past", "loading:past", "exporting:now", "registering:next",
  ]);
});

test("the taught model goes through every stage, also when the backend does not say which part it is", () => {
  const expected = ["starting:past", "loading:past", "training:now", "saving:next", "exporting:next", "registering:next"];
  assert.deepEqual(states(trailOf({ stage: "training", run: { kind: "trained", number: 2, count: 2 } })), expected);
  assert.deepEqual(states(trailOf({ stage: "training" })), expected);
});

test("a part says its place, a single part has no count, and an unknown one says nothing", () => {
  assert.equal(partText({ kind: "baseline", number: 1, count: 2 }), "Part 1 of 2: making the untouched copy");
  assert.equal(partText({ kind: "trained", number: 1, count: 1 }), "Teaching your model");
  assert.equal(partText(null), null);
  assert.equal(partText(undefined), null);
});

test("the time left waits for enough steps and enough time", () => {
  assert.equal(secondsLeft([], 100), null);
  assert.equal(secondsLeft([{ step: 1, at: 0 }, { step: 3, at: 60_000 }], 100), null);
  assert.equal(secondsLeft([{ step: 1, at: 0 }, { step: 20, at: 10_000 }], 100), null);
  assert.equal(secondsLeft([{ step: 10, at: 0 }, { step: 20, at: 60_000 }], 100), 480);
  assert.equal(secondsLeft([{ step: 10, at: 0 }, { step: 20, at: 60_000 }], 0), null);
});

test("readings keep only moves, and start again when the steps go back", () => {
  const one = addReading([], { step: 5, at: 0 });
  assert.equal(addReading(one, { step: 5, at: 3000 }), one);
  assert.deepEqual(addReading(one, { step: 0, at: 6000 }), [{ step: 0, at: 6000 }]);
  let many = [];
  for (let step = 0; step < 100; step++) many = addReading(many, { step, at: step });
  assert.equal(many.length, 60);
  assert.equal(many.at(-1).step, 99);
});

test("a rough time gets coarser when it is long", () => {
  assert.equal(aboutTime(20), "less than a minute");
  assert.equal(aboutTime(12 * 60), "about 12 min");
  assert.equal(aboutTime(33 * 60), "about 35 min");
  assert.equal(aboutTime(59 * 60), "about 1 h");
  assert.equal(aboutTime(118 * 60), "about 2 h");
  assert.equal(aboutTime(101 * 60), "about 1 h 40 min");
});

test("the loss is read as falling, flat, very low, rising, unchanged or too early", () => {
  const falling = curve(Array.from({ length: 20 }, (_, i) => 3 - i * 0.1));
  assert.equal(lossTrend(falling), "falling");
  assert.equal(lossTrend(curve([3, 2.5, 2, 1.5, 1.1, 1, 1.01, 0.99, 1, 1, 1, 0.99, 1, 1])), "flat");
  assert.equal(lossTrend(curve([2, 1.5, 1, 0.6, 0.4, 0.2, 0.1, 0.08, 0.05, 0.05])), "very-low");
  assert.equal(lossTrend(curve([1, 1, 1.1, 1.2, 1.4, 1.5, 1.8, 2, 2.2, 2.5])), "rising");
  assert.equal(lossTrend(curve(Array(12).fill(1.2))), "unchanged");
  assert.equal(lossTrend(curve([3, 2, 1])), "early");
});

test("the sentence for a falling loss differs once the run has ended", () => {
  assert.match(lossMeaning("falling", true), /^Falling: this is good/);
  assert.match(lossMeaning("falling", false), /could have learned more/);
});

test("points that are no numbers are dropped and the rest is in order", () => {
  assert.deepEqual(lossPoints([{ step: 2, loss: 1 }, { step: 1, loss: 2 }, { step: 3, loss: null }]), [{ step: 1, loss: 2 }, { step: 2, loss: 1 }]);
  assert.deepEqual(lossPoints(null), []);
});

test("the axis ends on a round number at or above the highest loss", () => {
  assert.deepEqual(lossTicks(curve([2.31, 1])), [0, 1.5, 3]);
  assert.deepEqual(lossTicks(curve([1])), [0, 0.5, 1]);
  assert.deepEqual(lossTicks(curve([0])), [0, 0.5, 1]);
  assert.equal(lossTicks(curve([0.93])).at(-1), 1);
  assert.equal(lossTicks(curve([14])).at(-1), 15);
});

test("a setting's value is written for a person", () => {
  assert.equal(settingValue("learningRate", { learningRate: 0.00005 }), "0.00005");
  assert.equal(settingValue("maxSeqLength", SETTINGS), "2,048 tokens");
  assert.equal(settingValue("compression", SETTINGS), "Small");
  assert.equal(settingValue("maxSteps", SETTINGS), "off");
  assert.equal(settingValue("includeBaseline", { includeBaseline: false }), "no");
  assert.equal(settingValue("epochs", {}), "not known");
});

test("a suggestion shows before and after, and only after for a job without settings", () => {
  assert.deepEqual(settingChanges(SETTINGS, { maxSeqLength: 1024 }), [
    { setting: "maxSeqLength", name: "Longest example", before: "2,048 tokens", after: "1,024 tokens" },
  ]);
  assert.equal(settingChanges(null, { batchSize: 1 })[0].before, null);
  assert.deepEqual(settingChanges(SETTINGS, {}), []);
});

test("a free name counts on, skips taken ones, and has a shape the server accepts", () => {
  assert.equal(freeName("my-tone", ["my-tone"]), "my-tone-2");
  assert.equal(freeName("my-tone", ["my-tone", "My-Tone-2"]), "my-tone-3");
  assert.equal(freeName("my-tone-2", ["my-tone-2"]), "my-tone-3");
  for (const name of ["x".repeat(60), "Old Name With Spaces", "_odd", "???"]) {
    assert.match(freeName(name, [name]), NAME_SHAPE);
  }
  const long = "x".repeat(40);
  assert.notEqual(freeName(long, [long]), long);
});

test("another run gets the base, examples, settings, changes and a free name", () => {
  assert.deepEqual(reuseRecipe(job(), ["base-7b"], ["my-tone"], { batchSize: 1 }), {
    baseId: "base-7b", stockModel: null, datasetId: "d1", ...SETTINGS, batchSize: 1, name: "my-tone-2",
  });
});

test("a typed base keeps its stock model, and an old job gives no settings", () => {
  assert.deepEqual(reuseRecipe(job({ settings: null }), ["other"], ["my-tone"]), {
    baseId: "base-7b", stockModel: "stock:7b", datasetId: "d1", name: "my-tone-2",
  });
});

test("a failure has a plain heading and says how far it came", () => {
  assert.equal(failureTitle({ suggestion: { code: "disk-full", text: "", changes: {} } }), "The disk is full");
  assert.equal(failureTitle({}), "Something went wrong");
  assert.equal(
    endedWhere(job({ run: { kind: "trained", number: 2, count: 2 } })),
    "It ended in part 2 of 2, at “Learn from your examples”, step 12 of 120.",
  );
  assert.equal(endedWhere(job({ stage: "loading", step: 0, totalSteps: 0 })), "It ended at “Load the model”.");
});

test("left-out examples are explained, and none says nothing", () => {
  assert.equal(leftOutText({ rowsDropped: 0 }), null);
  assert.equal(leftOutText({}), null);
  assert.match(leftOutText({ rowsDropped: 1 }), /^1 example was left out/);
  assert.match(leftOutText({ rowsDropped: 14, settings: SETTINGS }), /^14 examples .*\(2,048 tokens\)/);
});
