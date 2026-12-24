import assert from "node:assert/strict";
import { test } from "node:test";
import { activity, contextText, isRunOf, learningVerdict, nearestStep, partSettings, shelfAmount, shelves, speedText } from "./memoryMapModel.ts";

const hardware = { cardName: "Card", cardGb: 16, ramGb: 64, freeDiskGb: 400 };
const part = (id, place, gb, setting = null) => ({ id, place, label: id, gb, setting });

test("sizes and times read as a person says them", () => {
  assert.equal(contextText(8192), "8,192 tokens, about 12 pages");
  assert.equal(speedText(40), "about 30 words a second, faster than you can read");
  assert.equal(speedText(1), "about 0.8 words a second, too slow for a chat");
});

test("the card is over when its parts are more than it holds, and its end stays on the bar", () => {
  const [card, ram] = shelves([part("model", "card", 18)], hardware);
  assert.equal(card.over, true);
  assert.equal(card.showsLimit, true);
  assert.ok(card.scaleGb > 18);
  assert.equal(shelfAmount(card), "about 18 GB of 16 GB");
  assert.equal(ram.over, false);
  assert.equal(shelfAmount(ram), "64 GB");
});

test("the disk counts what it needs at the busiest moment, and its end shows only when it is near", () => {
  const parts = [part("download", "ssd", 20)];
  const roomy = shelves(parts, hardware, 45)[2];
  assert.equal(roomy.showsLimit, false);
  assert.equal(shelfAmount(roomy), "about 45 GB needed, 400 GB free");
  const full = shelves(parts, { ...hardware, freeDiskGb: 40 }, 45)[2];
  assert.equal(full.showsLimit, true);
  assert.equal(full.over, true);
});

test("a size that could not be read is said, never drawn as zero", () => {
  const found = shelves([part("model", "card", 6)], null);
  assert.deepEqual(found.map((shelf) => shelf.over), [false, false, false]);
  assert.deepEqual(found.map(shelfAmount), ["about 6 GB, size not known", "size not known", "free space not known"]);
});

test("without an estimate the verdict says why", () => {
  assert.equal(learningVerdict(null, false).title, "Choose a model first.");
  assert.equal(learningVerdict(null, true).title, "We cannot tell for this model.");
});

test("a block offers the settings that change its size, and the untouched copy only while learning", () => {
  assert.deepEqual(partSettings(part("working", "card", 2, "maxSeqLength"), "learn"), ["maxSeqLength", "batchSize"]);
  assert.deepEqual(partSettings(part("file", "ssd", 2, "compression"), "learn"), ["compression", "includeBaseline"]);
  assert.deepEqual(partSettings(part("file", "ssd", 2, "compression"), "answer"), ["compression"]);
  assert.deepEqual(partSettings(part("model", "card", 2, "base"), "learn"), []);
});

test("a running job marks the blocks it uses at its stage", () => {
  const trained = { kind: "trained", number: 2, count: 2 };
  assert.deepEqual([...activity({ stage: "training", run: trained }).inUse], ["model-card", "learned-card", "working-card", "parked-ram"]);
  assert.deepEqual([...activity({ stage: "loading", run: trained }).inUse], ["download-ssd", "model-card"]);
  assert.deepEqual([...activity({ stage: "loading", run: { kind: "baseline", number: 1, count: 2 } }).inUse], ["download-ssd"]);
  assert.equal(activity(null), null);
  assert.equal(activity({ stage: "done", run: null }), null);
});

test("a slider shows a value that is not one of its steps at the nearest step", () => {
  assert.equal(nearestStep([256, 512, 1024], 1000), 2);
  assert.equal(nearestStep([256, 512, 1024], 256), 0);
});

test("blocks belong to the running job only when it makes what the recipe describes", () => {
  const settings = { maxSeqLength: 2048, loraRank: 16, batchSize: 2, compression: "q4_k_m", includeBaseline: true };
  const mine = { baseId: "owner/A-4B", ...settings };
  const active = { stage: "training", run: null, baseModel: "owner/A-4B", settings };
  assert.equal(isRunOf(active, mine), true);
  assert.equal(isRunOf(active, { ...mine, baseId: "owner/B-9B" }), false);
  assert.equal(isRunOf(active, { ...mine, loraRank: 64 }), false);
  assert.equal(isRunOf({ ...active, settings: null }, mine), false);
});
