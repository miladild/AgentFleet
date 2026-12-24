import assert from "node:assert/strict";
import { test } from "node:test";
import { baseMeaning, baseName, countLeftOut, estimateWords, gbText, lengthGroups, limitForAll, minutesText, numberText, parseNumber, roomIdeas } from "./guidedModel.ts";
import { emptyRecipe } from "./recipeModel.ts";

const bases = [
  { id: "maker/Small-4B", stockModel: "small:4b", note: "Quick." },
  { id: "maker/Large-9B", stockModel: "large:9b", note: "Slow." },
  { id: "maker/Middle-8B", stockModel: "middle:8b", note: "Middle." },
  { id: "maker/Tiny-0.6B", stockModel: "tiny:0.6b", note: "Tiny." },
];
const recipe = (changes = {}) => ({ ...emptyRecipe(bases, []), ...changes });
const estimate = (changes = {}) => ({ parts: [], totalGb: 7.06, cardGb: 16, verdict: "fits", minutes: 35.2, diskGb: 24.2, freeDiskGb: 410, leftOut: 0, warnings: [], ...changes });

test("an example that is exactly as long as the limit takes part", () => {
  assert.equal(countLeftOut([2047, 2048, 2049], 2048), 1);
  assert.equal(countLeftOut([], 2048), 0);
});

test("every example is in one group, and a group can be partly left out", () => {
  const groups = lengthGroups([0, 256, 257, 512, 3000, 3001, 8192], 3000);
  assert.deepEqual(groups, [
    { upTo: 256, count: 2, leftOut: 0 },
    { upTo: 512, count: 2, leftOut: 0 },
    { upTo: 1024, count: 0, leftOut: 0 },
    { upTo: 2048, count: 0, leftOut: 0 },
    { upTo: 4096, count: 2, leftOut: 1 },
    { upTo: 8192, count: 1, leftOut: 1 },
  ]);
  assert.deepEqual(lengthGroups([8193], 8192).at(-1), { upTo: null, count: 1, leftOut: 1 });
});

test("the limit for all is offered only when it brings examples back", () => {
  assert.equal(limitForAll([100, 2048], 2048), null);
  assert.deepEqual(limitForAll([100, 2049], 2048), { limit: 2304, leftOut: 0 });
  assert.deepEqual(limitForAll([3000, 9000], 2048), { limit: 8192, leftOut: 1 });
  assert.equal(limitForAll([100, 9000], 2048), null);
  assert.equal(limitForAll([], 2048), null);
});

test("ways to make room name what they cost and change only one thing each", () => {
  const ideas = roomIdeas(recipe({ baseId: "maker/Large-9B", loraRank: 64, batchSize: 4 }), bases, [900, 1500, 1800]);
  assert.deepEqual(ideas.map((idea) => idea.patch), [{ batchSize: 1 }, { maxSeqLength: 1024 }, { loraRank: 16 }, { baseId: "maker/Middle-8B" }]);
  assert.equal(ideas[1].cost, "Leaves out 2 more examples.");
});

test("no way is offered that changes nothing or leaves no example", () => {
  assert.deepEqual(roomIdeas(recipe({ batchSize: 1, maxSeqLength: 512 }), bases, null), []);
  assert.deepEqual(roomIdeas(recipe({ batchSize: 1 }), bases, [1500]), []);
  assert.deepEqual(roomIdeas(recipe({ batchSize: 1, maxSeqLength: 512, baseId: "maker/Large-9B", stockModel: "large:9b" }), bases, null), []);
  assert.equal(roomIdeas(recipe({ batchSize: 1, maxSeqLength: 2304 }), bases, null)[0].patch.maxSeqLength, 1280);
});

test("the estimate is put in words, with what is not known left out", () => {
  assert.deepEqual(estimateWords(estimate()), {
    tone: "good",
    verdict: "Fits",
    memory: "about 7.1 GB of 16 GB graphics memory",
    time: "about 35 min",
    disk: "about 24 GB of disk space, 410 GB is free",
    diskShort: false,
  });
  const unknown = estimateWords(estimate({ verdict: "unknown", cardGb: null, freeDiskGb: null }));
  assert.equal(unknown.verdict, "Cannot tell whether it fits");
  assert.equal(unknown.memory, "about 7.1 GB of graphics memory");
  assert.equal(unknown.disk, "about 24 GB of disk space");
  assert.equal(estimateWords(estimate({ freeDiskGb: 24.1 })).diskShort, true);
  assert.equal(estimateWords(estimate({ verdict: "tight" })).tone, "warn");
  assert.equal(estimateWords(estimate({ verdict: "too-big" })).tone, "bad");
});

test("figures read as a person would say them", () => {
  assert.deepEqual([0.4, 1.5, 89, 90, 150].map(minutesText), ["about 1 min", "about 2 min", "about 89 min", "about 1.5 hours", "about 2.5 hours"]);
  assert.deepEqual([0.3, 16, 19.94, 53.4, 1200].map(gbText), ["0.3 GB", "16 GB", "19.9 GB", "53 GB", "1,200 GB"]);
  assert.equal(baseName("maker/Some-Model3.5-4B"), "Some Model3.5 4B");
});

test("a base without a known size keeps the lab's note", () => {
  assert.equal(baseMeaning({ id: "maker/Other", stockModel: "other", note: "Uses tools." }), "Uses tools.");
  assert.match(baseMeaning(bases[3]), /^Tiny/);
});

test("typed numbers are plain digits, and small ones are shown without an exponent", () => {
  assert.deepEqual([" 12 ", ".5", "0.", "", "-1", "1e3", "x"].map(parseNumber), [12, 0.5, 0, null, null, null, null]);
  assert.deepEqual([3, 0.0002, 0.0000001].map(numberText), ["3", "0.0002", "0.0000001"]);
});
