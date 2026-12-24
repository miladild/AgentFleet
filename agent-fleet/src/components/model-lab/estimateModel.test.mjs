import assert from "node:assert/strict";
import { test } from "node:test";
import { answering, ASSUMED_EXAMPLES, ASSUMED_LENGTH, estimate, fitVerdict, waysToFit } from "./estimateModel.ts";

const nine = { weightsB: 9, layers: 32, width: 4096, loraWidths: 75776, contextBytesPerToken: 32768, tokensPerSecond: 1200 };
const four = { weightsB: 4, layers: 32, width: 2560, loraWidths: 55808, contextBytesPerToken: 32768, tokensPerSecond: 2400 };
const bases = [
  { id: "nine", stockModel: "nine:latest", note: "", size: nine },
  { id: "four", stockModel: "four:latest", note: "", size: four },
  { id: "unmeasured", stockModel: "x:latest", note: "", size: null },
];
const hardware = { cardName: "Card", cardGb: 16, ramGb: 64, freeDiskGb: 400 };
const recipe = {
  goal: null,
  baseId: "nine",
  stockModel: null,
  datasetId: "",
  name: "",
  epochs: 3,
  maxSteps: 0,
  learningRate: 0.0002,
  maxSeqLength: 2048,
  loraRank: 16,
  batchSize: 2,
  compression: "q4_k_m",
  includeBaseline: false,
};
const lengths = Array(80).fill(600);

const near = (actual, expected, margin = 0.005) => assert.ok(Math.abs(actual - expected) <= margin, `${actual} is not about ${expected}`);
const run = (changes = {}, on = hardware, of = lengths) => estimate({ ...recipe, ...changes }, bases, on, of);
const part = (result, id) => result.parts.find((entry) => entry.id === id).gb;

test("the parts of the learning run follow the formulas, and the card holds about 10.2 GB for 9 billion weights", () => {
  const result = run();
  near(part(result, "model"), 5.85);
  near(part(result, "learned"), 0.388);
  near(part(result, "working"), 2.8);
  near(part(result, "spare"), 1.2);
  near(part(result, "parked"), 1.074);
  near(part(result, "download"), 23.85);
  near(part(result, "file"), 5.49);
  near(result.totalGb, 10.238);
  assert.equal(result.verdict, "fits");
  assert.deepEqual(result.warnings, []);
});

test("the total is what lies on the card, not what lies on the other shelves", () => {
  const result = run();
  near(result.parts.filter((entry) => entry.place === "card").reduce((sum, entry) => sum + entry.gb, 0), result.totalGb, 1e-9);
});

test("each setting changes its own part", () => {
  near(part(run({ loraRank: 32 }), "learned"), 0.776);
  near(part(run({ batchSize: 4 }), "working"), 4.6);
  near(part(run({ maxSeqLength: 4096 }), "working"), 4.6);
  near(part(run({ compression: "q8_0" }), "file"), 9.54);
});

test("the verdict is tight above 85 % of the card and too big above 95 %", () => {
  assert.equal(fitVerdict(85, 100), "fits");
  assert.equal(fitVerdict(85.1, 100), "tight");
  assert.equal(fitVerdict(95, 100), "tight");
  assert.equal(fitVerdict(95.1, 100), "too-big");
  assert.equal(run({ maxSeqLength: 8192 }).verdict, "too-big");
  assert.equal(run({}, { ...hardware, cardGb: 11.5 }).verdict, "tight");
});

test("without a known card the parts are there and the verdict is unknown", () => {
  for (const on of [null, { ...hardware, cardGb: null }]) {
    const result = run({}, on);
    assert.equal(result.verdict, "unknown");
    assert.equal(result.cardGb, null);
    near(result.totalGb, 10.238);
  }
});

test("there is no estimate without a model, for a model without figures, or for a setting that is not a number", () => {
  assert.equal(run({ baseId: "" }), null);
  assert.equal(run({ baseId: "somebody/typed", stockModel: "typed:latest" }), null);
  assert.equal(run({ baseId: "unmeasured" }), null);
  assert.equal(run({ maxSeqLength: Number.NaN }), null);
});

test("the time is reading the examples, loading and writing the file, and the untouched copy adds the last two again", () => {
  // 80 examples of 600 tokens, 3 times, at 1,200 a second: 2 minutes.
  near(run().minutes, 2 + 2.75 + 7.3);
  near(run({ includeBaseline: true }).minutes, 2 + 2 * (2.75 + 7.3));
});

test("a number of steps replaces the passes, also when that is more than the passes", () => {
  // 80 examples are 10 steps for one pass.
  near(run({ maxSteps: 5 }).minutes, 1 / 3 + 10.05);
  near(run({ maxSteps: 60 }).minutes, 4 + 10.05);
});

test("examples that are left out cost no time", () => {
  const result = run({}, hardware, [...lengths, 5000, 6000]);
  assert.equal(result.leftOut, 2);
  near(result.minutes, run().minutes);
  assert.deepEqual(result.warnings, ["2 of 82 examples are longer than 2,048 tokens and will be left out."]);
});

test("an example of exactly the longest length takes part", () => {
  assert.equal(run({}, hardware, [2048, 2049]).leftOut, 1);
});

test("nothing to learn from is said, and the time stays a number", () => {
  const allOut = run({ maxSteps: 60 }, hardware, [5000]);
  assert.match(allOut.warnings[0], /Every example is longer/);
  near(allOut.minutes, 10.05);
  assert.match(run({}, hardware, []).warnings[0], /no examples/);
});

test("without known lengths the time is worked out for plain typical examples, and that is said", () => {
  const result = run({}, hardware, null);
  assert.equal(result.leftOut, null);
  near(result.minutes, run({}, hardware, Array(ASSUMED_EXAMPLES).fill(ASSUMED_LENGTH)).minutes);
  assert.match(result.warnings[0], /not known yet/);
});

test("the disk holds the download, the joined model and every finished file", () => {
  near(run().diskGb, 9 * 2.65 + 18 + 5.49);
  near(run({ includeBaseline: true }).diskGb, 9 * 2.65 + 18 + 2 * 5.49);
});

test("too little room on the disk is a warning, and a small model still needs the least the lab asks for", () => {
  assert.match(run({}, { ...hardware, freeDiskGb: 40 }).warnings[0], /needs about 48 GB, and 40 GB is free/);
  const small = run({ baseId: "four", maxSeqLength: 2048 }, { ...hardware, freeDiskGb: 15 });
  assert.match(small.warnings[0], /needs about 22 GB/);
  assert.deepEqual(run({}, { ...hardware, freeDiskGb: null }).warnings, []);
});

test("an untouched copy that does not go on the card uncompressed is a warning", () => {
  assert.match(run({ includeBaseline: true }).warnings[0], /about 18 GB, and the graphics card has 16 GB/);
  assert.deepEqual(run({ includeBaseline: true }, { ...hardware, cardGb: 24 }).warnings, []);
  assert.deepEqual(run({ includeBaseline: true, baseId: "four" }).warnings, []);
  assert.deepEqual(run({ includeBaseline: true }, { ...hardware, cardGb: null }).warnings, []);
});

test("every way to make room brings the recipe under the limit", () => {
  const tooBig = { ...recipe, maxSeqLength: 8192 };
  const ways = waysToFit(tooBig, nine, 16);
  assert.deepEqual(ways.map((way) => way.patch), [{ maxSeqLength: 4096 }, { batchSize: 1 }]);
  for (const way of ways) assert.equal(run({ ...tooBig, ...way.patch }).verdict, "fits");
});

test("no way is offered when it fits, when the card is unknown, or when only a smaller model helps", () => {
  assert.deepEqual(waysToFit(recipe, nine, 16), []);
  assert.deepEqual(waysToFit({ ...recipe, maxSeqLength: 8192 }, nine, null), []);
  assert.deepEqual(waysToFit(recipe, nine, 6), []);
});

test("all three together are offered when no single change is enough", () => {
  const heavy = { ...recipe, maxSeqLength: 8192, batchSize: 8, loraRank: 64 };
  const ways = waysToFit(heavy, nine, 12);
  assert.deepEqual(ways.map((way) => way.patch), [{ maxSeqLength: 1024, batchSize: 1, loraRank: 16 }]);
});

test("a finished model that fits lies on the card with its conversation memory, and only its file is on the disk", () => {
  const picture = answering("q4_k_m", four, hardware, 16384);
  assert.equal(picture.fit, "card");
  near(picture.fileGb, 2.44);
  near(picture.conversationGb, 0.537);
  assert.deepEqual(picture.parts.map((entry) => `${entry.id}-${entry.place}`), ["file-card", "conversation-card", "spare-card", "file-ssd"]);
  near(picture.tokensPerSecond, 71.8, 0.1);
});

test("a model that does not fit is split by whole layers, and the conversation memory goes with them", () => {
  const picture = answering("q8_0", nine, { ...hardware, cardGb: 8 }, 32768);
  assert.equal(picture.fit, "split");
  assert.ok(picture.layersOnCard > 0 && picture.layersOnCard < 32);
  const on = (place, id) => picture.parts.find((entry) => entry.place === place && entry.id === id).gb;
  near(on("card", "file") + on("ram", "file"), picture.fileGb, 1e-9);
  near(on("card", "conversation") / picture.conversationGb, picture.layersOnCard / 32, 1e-9);
  assert.ok(on("card", "file") + on("card", "conversation") + 1.2 <= 8);
  assert.ok(picture.tokensPerSecond < answering("q8_0", nine, hardware, 32768).tokensPerSecond);
});

test("a model larger than the card and the free memory is too big, and an unknown size is not guessed", () => {
  const little = { ...hardware, cardGb: 4, ramGb: 8 };
  assert.equal(answering("q8_0", nine, little, 16384).fit, "too-big");
  assert.equal(answering("q8_0", nine, little, 16384).tokensPerSecond, null);
  assert.equal(answering("q8_0", nine, { ...little, ramGb: null }, 16384).fit, "unknown");
  assert.equal(answering("q4_k_m", nine, null, 16384).fit, "unknown");
});
