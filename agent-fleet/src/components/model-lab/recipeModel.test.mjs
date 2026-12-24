import assert from "node:assert/strict";
import { test } from "node:test";
import { applyGoal, baseForGoal, emptyRecipe, freeName, recipeProblems, restoreRecipe, settingProblem, STRENGTHS, strengthOf, toRequest, weightsOf } from "./recipeModel.ts";
import { COMPRESSIONS, LORA_RANKS, RANGES } from "./recipeSettings.ts";

const size = (weightsB) => ({ weightsB, layers: 32, width: 2560, loraWidths: 55808, contextBytesPerToken: 32768, tokensPerSecond: 2400 });
const bases = [
  { id: "maker/Small-4B", stockModel: "small:4b", note: "Quick.", size: size(4) },
  { id: "maker/Large-9B", stockModel: "large:9b", note: "Slow.", size: size(9) },
  { id: "maker/Tiny-0.6B", stockModel: "tiny:0.6b", note: "Tiny.", size: size(0.6) },
];
const datasets = [
  { id: "a".repeat(32), name: "Support replies", examples: 430, createdUtc: "2026-12-01T10:00:00Z" },
  { id: "b".repeat(32), name: "Commit messages", examples: 38, createdUtc: "2026-12-02T10:00:00Z" },
];

const ready = (changes = {}) => ({ ...emptyRecipe(bases, datasets), name: "our-tone", ...changes });
const problems = (changes = {}) => recipeProblems(ready(changes), bases, datasets);

/** A problem for exactly this field, or none at all. */
function assertProblem(changes, field) {
  assert.deepEqual(Object.keys(problems(changes)), field === null ? [] : [field], JSON.stringify(changes));
}

test("an empty recipe has the first base and dataset, the standard settings and no name", () => {
  const recipe = emptyRecipe(bases, datasets);
  assert.deepEqual(recipe, {
    goal: null,
    baseId: "maker/Small-4B",
    stockModel: null,
    datasetId: datasets[0].id,
    name: "",
    epochs: 3,
    maxSteps: 0,
    learningRate: 0.0002,
    maxSeqLength: 2048,
    loraRank: 16,
    batchSize: 2,
    compression: "q4_k_m",
    includeBaseline: true,
  });
  assert.deepEqual(Object.keys(recipeProblems(recipe, bases, datasets)), ["name"]);
});

test("without bases or datasets the choices are open, and both are named as missing", () => {
  const recipe = emptyRecipe([], []);
  assert.equal(recipe.baseId, "");
  assert.equal(recipe.datasetId, "");
  assert.deepEqual(Object.keys(recipeProblems(recipe, [], [])).sort(), ["baseId", "datasetId", "name"]);
});

test("whole numbers are accepted up to both ends of their range and not beyond", () => {
  for (const setting of ["epochs", "maxSteps", "maxSeqLength", "batchSize"]) {
    const { min, max } = RANGES[setting];
    assertProblem({ [setting]: min }, null);
    assertProblem({ [setting]: max }, null);
    assertProblem({ [setting]: min - 1 }, setting);
    assertProblem({ [setting]: max + 1 }, setting);
    assertProblem({ [setting]: min + 0.5 }, setting);
    assertProblem({ [setting]: Number.NaN }, setting);
  }
});

test("the ranges are the ones of the server", () => {
  const ends = Object.fromEntries(Object.entries(RANGES).map(([setting, { min, max }]) => [setting, [min, max]]));
  assert.deepEqual(ends, { epochs: [1, 10], maxSteps: [0, 100000], learningRate: [0, 0.01], maxSeqLength: [256, 8192], batchSize: [1, 8] });
});

test("the learning rate is above 0 and at most 0.01", () => {
  assertProblem({ learningRate: 0.01 }, null);
  assertProblem({ learningRate: 0.0000001 }, null);
  assertProblem({ learningRate: 0 }, "learningRate");
  assertProblem({ learningRate: -0.0001 }, "learningRate");
  assertProblem({ learningRate: 0.0100001 }, "learningRate");
  assertProblem({ learningRate: Number.POSITIVE_INFINITY }, "learningRate");
  assertProblem({ learningRate: Number.NaN }, "learningRate");
  assert.match(settingProblem("learningRate", 1), /at most 0\.01/);
});

test("only the listed ranks and compressions are accepted", () => {
  for (const loraRank of LORA_RANKS) assertProblem({ loraRank }, null);
  for (const loraRank of [0, 7, 12, 65, 128]) assertProblem({ loraRank }, "loraRank");
  for (const { id } of COMPRESSIONS) assertProblem({ compression: id }, null);
  assertProblem({ compression: "f16" }, "compression");
});

test("a name has 1 to 40 small letters, digits, dots, hyphens and underscores, and starts with a letter or digit", () => {
  for (const name of ["a", "7", "a".repeat(40), "a.b-c_d", "  our-tone  "]) assertProblem({ name }, null);
  for (const name of ["", "   ", "a".repeat(41), "Our-tone", "our tone", "-tone", ".tone", "_tone", "tone/two", "töne"]) assertProblem({ name }, "name");
});

test("a dataset must be in the list", () => {
  assertProblem({ datasetId: datasets[1].id }, null);
  assertProblem({ datasetId: "" }, "datasetId");
  assertProblem({ datasetId: "gone" }, "datasetId");
});

test("a base is in the list, or typed with its stock model", () => {
  assertProblem({ baseId: "" }, "baseId");
  assertProblem({ baseId: "owner/Other-7B" }, "baseId");
  assertProblem({ baseId: "owner/Other-7B", stockModel: "other:7b" }, null);
  assertProblem({ baseId: " owner/Other-7B ", stockModel: " other:7b " }, null);
  assertProblem({ baseId: "owner/Other-7B", stockModel: "" }, "stockModel");
  assertProblem({ baseId: "owner/Other-7B", stockModel: "Other:7B" }, "stockModel");
  assertProblem({ baseId: "owner/Other-7B", stockModel: "o".repeat(96) }, null);
  assertProblem({ baseId: "owner/Other-7B", stockModel: "o".repeat(97) }, "stockModel");
  for (const baseId of ["", "Other-7B", "owner/", "/Other", "owner/a/b", "owner/Other 7B", ".owner/Other"]) assertProblem({ baseId, stockModel: "other:7b" }, "baseId");
});

test("a typed base that is in the list takes only its own stock model", () => {
  assertProblem({ baseId: "maker/Small-4B", stockModel: "" }, null);
  assertProblem({ baseId: "maker/Small-4B", stockModel: "small:4b" }, null);
  assertProblem({ baseId: "maker/Small-4B", stockModel: "large:9b" }, "stockModel");
  assert.equal(toRequest(ready({ baseId: "maker/Small-4B", stockModel: "" }), bases, datasets).stockModel, "small:4b");
});

test("the request holds every setting, trimmed, with the stock model of the base", () => {
  const request = toRequest(ready({ goal: "tone", name: " our-tone ", loraRank: 32, batchSize: 1, compression: "q8_0", includeBaseline: false }), bases, datasets);
  assert.deepEqual(request, {
    baseModel: "maker/Small-4B",
    stockModel: "small:4b",
    datasetId: datasets[0].id,
    name: "our-tone",
    epochs: 3,
    maxSteps: 0,
    learningRate: 0.0002,
    maxSeqLength: 2048,
    includeBaseline: false,
    loraRank: 32,
    batchSize: 1,
    compression: "q8_0",
  });
  const typed = toRequest(ready({ baseId: " owner/Other-7B ", stockModel: " other:7b " }), bases, datasets);
  assert.equal(typed.baseModel, "owner/Other-7B");
  assert.equal(typed.stockModel, "other:7b");
});

test("there is no request while something is wrong", () => {
  assert.equal(toRequest(ready({ name: "" }), bases, datasets), null);
  assert.equal(toRequest(ready({ epochs: 11 }), bases, datasets), null);
});

test("the size of a base comes from its figures, else from its id", () => {
  assert.equal(weightsOf(bases[1]), 9);
  assert.equal(weightsOf({ id: "maker/Model3.5-4B", stockModel: "m", note: "" }), 4);
  assert.equal(weightsOf({ id: "maker/Model3-0.6B-it", stockModel: "m", note: "", size: null }), 0.6);
  assert.equal(weightsOf({ id: "maker/Model-4bit", stockModel: "m", note: "" }), null);
});

test("a try starts from the smallest base, other goals from the smallest that is good enough for work", () => {
  assert.equal(baseForGoal("try", bases).id, "maker/Tiny-0.6B");
  assert.equal(baseForGoal("tone", [...bases].reverse()).id, "maker/Small-4B");
  assert.equal(baseForGoal("tone", [bases[2]]).id, "maker/Tiny-0.6B");
  const unknown = { id: "maker/Unknown", stockModel: "u", note: "" };
  assert.equal(baseForGoal("task", [unknown]), unknown);
  assert.equal(baseForGoal("task", []), null);
});

test("a goal sets the model, how strongly to teach, and a name; the rest stays", () => {
  const start = { ...emptyRecipe(bases, datasets), datasetId: datasets[1].id, maxSeqLength: 1024, includeBaseline: false };
  const recipe = applyGoal(start, "try", bases);
  assert.deepEqual(recipe, { ...start, goal: "try", baseId: "maker/Tiny-0.6B", name: "first-try", ...STRENGTHS.gentle });
  assert.equal(start.goal, null);
  assert.deepEqual(Object.keys(recipeProblems(recipe, bases, datasets)), []);
});

test("every goal gives a recipe that can be sent", () => {
  for (const goal of ["tone", "format", "task", "facts", "try"]) {
    assert.notEqual(toRequest(applyGoal(emptyRecipe(bases, datasets), goal, bases), bases, datasets), null, goal);
  }
});

test("another goal replaces a suggested name, and keeps a typed one", () => {
  const tone = applyGoal(emptyRecipe(bases, datasets), "tone", bases, ["our-tone"]);
  assert.equal(tone.name, "our-tone-2");
  assert.equal(applyGoal(tone, "try", bases).name, "first-try");
  assert.equal(applyGoal({ ...tone, name: "shop-helper" }, "try", bases).name, "shop-helper");
});

test("another goal keeps a typed base, and the same goal changes nothing", () => {
  const typed = ready({ baseId: "owner/Other-7B", stockModel: "" });
  assert.equal(applyGoal(typed, "try", bases).baseId, "owner/Other-7B");
  assert.equal(applyGoal(typed, "try", bases).stockModel, "");
  const changed = { ...applyGoal(ready(), "tone", bases), epochs: 7, baseId: "maker/Large-9B" };
  assert.equal(applyGoal(changed, "tone", bases), changed);
});

test("a strength is recognised by all its settings", () => {
  for (const name of Object.keys(STRENGTHS)) assert.equal(strengthOf(ready(STRENGTHS[name])), name);
  assert.equal(strengthOf(ready()), "normal");
  assert.equal(strengthOf(ready({ epochs: 5 })), null);
  assert.equal(strengthOf(ready({ maxSteps: 10 })), null);
});

test("a free name has the server's shape and is not one of the taken", () => {
  assert.equal(freeName("our-tone", []), "our-tone");
  assert.equal(freeName("our-tone", ["our-tone"]), "our-tone-2");
  assert.equal(freeName("our-tone", ["our-tone", "our-tone-2"]), "our-tone-3");
  assert.equal(freeName("our-tone-2", ["our-tone-2"]), "our-tone-3");
  assert.equal(freeName("  Our Tone! ", []), "our-tone");
  assert.equal(freeName("Our Tone", ["OUR-TONE"]), "our-tone-2");
  assert.equal(freeName("***", []), "my-model");
  assert.equal(freeName("", ["my-model"]), "my-model-2");
});

test("a free name stays within 40 characters", () => {
  const long = "a".repeat(40);
  assert.equal(freeName("a".repeat(41), []), long);
  assert.equal(freeName(long, [long]), `${"a".repeat(38)}-2`);
  const taken = [long, ...Array.from({ length: 98 }, (_, index) => freeNameEnding(index + 2))];
  assert.equal(freeName(long, taken), `${"a".repeat(36)}-100`);
});

function freeNameEnding(number) {
  const ending = `-${number}`;
  return "a".repeat(40 - ending.length) + ending;
}

test("a kept recipe comes back as it was", () => {
  const recipe = ready({ goal: "task", epochs: 5, compression: "q8_0", includeBaseline: false });
  assert.deepEqual(restoreRecipe(JSON.parse(JSON.stringify(recipe)), bases, datasets), recipe);
  const typed = ready({ baseId: "owner/Other-7B", stockModel: "other:7b" });
  assert.deepEqual(restoreRecipe(typed, bases, datasets), typed);
});

test("anything that is not a recipe gives an empty one", () => {
  for (const saved of [null, undefined, 3, "text", [], {}, { unknown: 1 }]) {
    assert.deepEqual(restoreRecipe(saved, bases, datasets), emptyRecipe(bases, datasets));
  }
});

test("a kept value that is broken or out of range falls back, the others stay", () => {
  const saved = { ...ready({ batchSize: 4 }), goal: "toString", epochs: 11, maxSteps: "5", learningRate: null, loraRank: 12, compression: "f16", includeBaseline: "yes", name: "Bad Name", extra: 1 };
  assert.deepEqual(restoreRecipe(saved, bases, datasets), { ...emptyRecipe(bases, datasets), batchSize: 4 });
});

test("a base that is gone falls back to the first, examples that are gone leave the choice open", () => {
  const gone = restoreRecipe(ready({ baseId: "maker/Gone-4B", datasetId: "gone" }), bases, datasets);
  assert.equal(gone.baseId, "maker/Small-4B");
  assert.equal(gone.datasetId, "");
  const halfTyped = restoreRecipe(ready({ baseId: "owner/Other-7B", stockModel: "" }), bases, datasets);
  assert.equal(halfTyped.baseId, "maker/Small-4B");
  assert.equal(halfTyped.stockModel, null);
});
