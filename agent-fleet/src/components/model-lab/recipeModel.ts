import type { ModelLabDataset, ModelLabTrainingBase, ModelLabTrainingRequest } from "@/wire/modelLab";
import { isRecord } from "../shared/guards.ts";
import type { Recipe, RecipeGoal } from "./recipe";
import { COMPRESSIONS, LORA_RANKS, NAME_LIMIT, NAME_SHAPE, RANGES } from "./recipeSettings.ts";

/*
  The rules of a recipe that do not need the screen: how one starts, what a goal fills in, what stands in the way of sending it,
  and the request it becomes. The server checks everything again with the same rules (ModelLabTrainingService.Validation.cs).
*/

/** How strongly the model is taught: a name for four settings that belong together. */
export type Strength = "gentle" | "normal" | "thorough";
export type StrengthSettings = Pick<Recipe, "epochs" | "maxSteps" | "learningRate" | "loraRank">;

export const STRENGTHS: Record<Strength, StrengthSettings> = {
  gentle: { epochs: 2, maxSteps: 0, learningRate: 0.0001, loraRank: 8 },
  normal: { epochs: RANGES.epochs.start, maxSteps: RANGES.maxSteps.start, learningRate: RANGES.learningRate.start, loraRank: 16 },
  thorough: { epochs: 4, maxSteps: 0, learningRate: 0.0002, loraRank: 32 },
};

/** What each goal fills in. Only a try starts from the smallest model. */
const GOALS: Record<RecipeGoal, { name: string; strength: Strength; smallest: boolean }> = {
  tone: { name: "our-tone", strength: "normal", smallest: false },
  format: { name: "our-format", strength: "normal", smallest: false },
  task: { name: "one-job", strength: "normal", smallest: false },
  facts: { name: "our-facts", strength: "normal", smallest: false },
  try: { name: "first-try", strength: "gentle", smallest: true },
};

/** Models below this many billion weights are for trying the path, not for work. */
export const TINY_BELOW_B = 2;

/** The shapes the server accepts for a typed base and for its stock model. */
const HUGGING_FACE_ID = /^[A-Za-z0-9][A-Za-z0-9_.-]*\/[A-Za-z0-9_.-]+$/;
const STOCK_MODEL = /^[a-z0-9][a-z0-9._:/-]{0,95}$/;

/** The recipe before anything is decided: the first base and dataset, and the standard settings. */
export function emptyRecipe(bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): Recipe {
  return {
    goal: null,
    baseId: bases[0]?.id ?? "",
    stockModel: null,
    datasetId: datasets[0]?.id ?? "",
    name: "",
    ...STRENGTHS.normal,
    maxSeqLength: RANGES.maxSeqLength.start,
    batchSize: RANGES.batchSize.start,
    compression: "q4_k_m",
    includeBaseline: true,
  };
}

/** Billions of weights of a listed base: the lab's figure, else the number in its id (…-4B). Null when neither is there. */
export function weightsOf(base: ModelLabTrainingBase): number | null {
  if (base.size) return base.size.weightsB;
  const found = /(?:^|[-_/])(\d+(?:\.\d+)?)b(?![a-z0-9])/i.exec(base.id);
  return found ? Number(found[1]) : null;
}

/** The listed base to suggest for a goal: the smallest one for a try, else the smallest that is good enough for work. */
export function baseForGoal(goal: RecipeGoal, bases: ModelLabTrainingBase[]): ModelLabTrainingBase | null {
  const bySize = bases
    .map((base) => ({ base, weights: weightsOf(base) }))
    .filter((entry): entry is { base: ModelLabTrainingBase; weights: number } => entry.weights !== null)
    .sort((a, b) => a.weights - b.weights);
  const fitting = GOALS[goal].smallest ? bySize[0] : bySize.find((entry) => entry.weights >= TINY_BELOW_B);
  return fitting?.base ?? bases[0] ?? null;
}

/**
 * The recipe for another goal: a fitting model, how strongly to teach, and a name. A typed name, a typed base, the examples and the
 * other settings stay. The goal the recipe already has changes nothing, so coming back to the question is safe.
 */
export function applyGoal(recipe: Recipe, goal: RecipeGoal, bases: ModelLabTrainingBase[], taken: readonly string[] = []): Recipe {
  if (recipe.goal === goal) return recipe;
  return {
    ...recipe,
    ...STRENGTHS[GOALS[goal].strength],
    goal,
    baseId: recipe.stockModel === null ? (baseForGoal(goal, bases)?.id ?? recipe.baseId) : recipe.baseId,
    name: isSuggestedName(recipe.name) ? freeName(GOALS[goal].name, taken) : recipe.name,
  };
}

/** Whether nobody typed this name: it is empty, or one a goal filled in. */
function isSuggestedName(name: string): boolean {
  const stem = name.trim().replace(/-\d{1,2}$/, "");
  return stem === "" || Object.values(GOALS).some((goal) => goal.name === stem);
}

/** Which of the named strengths the settings are, or null when somebody set them by hand. */
export function strengthOf(recipe: Recipe): Strength | null {
  const names = Object.keys(STRENGTHS) as Strength[];
  return names.find((name) => (Object.keys(STRENGTHS[name]) as (keyof StrengthSettings)[]).every((key) => STRENGTHS[name][key] === recipe[key])) ?? null;
}

/**
 * What stands in the way of sending the recipe, in plain words, by the recipe's field ("baseId", "stockModel", "datasetId", "name" or a
 * setting). An empty object means it can be sent.
 */
export function recipeProblems(recipe: Recipe, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): Partial<Record<string, string>> {
  const problems: Partial<Record<keyof Recipe, string>> = { ...baseProblems(recipe, bases) };
  if (!datasets.some((dataset) => dataset.id === recipe.datasetId)) problems.datasetId = "Pick the examples it should learn from.";

  const name = recipe.name.trim();
  if (name === "") problems.name = "Give your model a name.";
  else if (!NAME_SHAPE.test(name)) {
    problems.name = `Use small letters, digits, dots, hyphens or underscores, ${NAME_LIMIT} at most, starting with a letter or digit.`;
  }

  for (const setting of Object.keys(RANGES) as (keyof typeof RANGES)[]) {
    const problem = settingProblem(setting, recipe[setting]);
    if (problem !== null) problems[setting] = problem;
  }
  if (!LORA_RANKS.some((rank) => rank === recipe.loraRank)) problems.loraRank = `Pick one of ${LORA_RANKS.join(", ")}.`;
  if (!COMPRESSIONS.some((entry) => entry.id === recipe.compression)) problems.compression = "Pick one of the sizes.";
  return problems;
}

/** The problem with a number for a setting, or null when the server accepts it. */
export function settingProblem(setting: keyof typeof RANGES, value: number): string | null {
  const { min, max } = RANGES[setting];
  if (setting === "learningRate") {
    return Number.isFinite(value) && value > min && value <= max ? null : `Use a number above ${min} and at most ${max}, such as ${RANGES.learningRate.start}.`;
  }
  return Number.isInteger(value) && value >= min && value <= max ? null : `Use a whole number from ${min} to ${max.toLocaleString("en-US")}.`;
}

function baseProblems(recipe: Recipe, bases: ModelLabTrainingBase[]): Partial<Record<"baseId" | "stockModel", string>> {
  const id = recipe.baseId.trim();
  const listed = bases.find((base) => base.id === id);
  if (recipe.stockModel === null) return listed ? {} : { baseId: "Pick the model it starts from." };

  const stock = recipe.stockModel.trim();
  // The server knows the stock model of a listed base by itself, and refuses another one.
  if (listed) return stock === "" || stock === listed.stockModel ? {} : { stockModel: `For this model it must be ${listed.stockModel}.` };
  const problems: Partial<Record<"baseId" | "stockModel", string>> = {};
  if (!HUGGING_FACE_ID.test(id)) problems.baseId = "Type its name on Hugging Face, such as owner/Some-Model-7B.";
  if (!STOCK_MODEL.test(stock)) problems.stockModel = "Type the matching Ollama model, such as qwen3:8b.";
  return problems;
}

/** The body of the start request, or null while something stands in the way. */
export function toRequest(recipe: Recipe, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): ModelLabTrainingRequest | null {
  if (Object.keys(recipeProblems(recipe, bases, datasets)).length > 0) return null;
  const baseModel = recipe.baseId.trim();
  const listed = bases.find((base) => base.id === baseModel);
  return {
    baseModel,
    stockModel: listed?.stockModel ?? (recipe.stockModel ?? "").trim(),
    datasetId: recipe.datasetId,
    name: recipe.name.trim(),
    epochs: recipe.epochs,
    maxSteps: recipe.maxSteps,
    learningRate: recipe.learningRate,
    maxSeqLength: recipe.maxSeqLength,
    includeBaseline: recipe.includeBaseline,
    loraRank: recipe.loraRank,
    batchSize: recipe.batchSize,
    compression: recipe.compression,
  };
}

/** A name the server accepts that is close to the wanted one and not taken: "our tone" becomes our-tone, then our-tone-2. */
export function freeName(wanted: string, taken: readonly string[]): string {
  const used = new Set(taken.map((name) => name.trim().toLowerCase()));
  const shaped = shapeName(wanted) || "my-model";
  if (!used.has(shaped)) return shaped;
  const numbered = /^(.+)-(\d{1,2})$/.exec(shaped);
  const stem = numbered ? numbered[1] : shaped;
  for (let number = numbered ? Number(numbered[2]) + 1 : 2; ; number++) {
    const ending = `-${number}`;
    const candidate = stem.slice(0, NAME_LIMIT - ending.length) + ending;
    if (!used.has(candidate)) return candidate;
  }
}

/** The text with everything a name cannot hold turned into hyphens, or "" when nothing is left. */
function shapeName(text: string): string {
  return text
    .toLowerCase()
    .replace(/[^a-z0-9._-]+/g, "-")
    .replace(/^[^a-z0-9]+/, "")
    .slice(0, NAME_LIMIT)
    .replace(/[^a-z0-9]+$/, "");
}

/**
 * A recipe kept in the browser, read back. What is missing, broken or no longer accepted falls back to the start value. Examples that
 * are gone leave the choice open: the lab must not teach from another set without being asked. Call it once the lists are loaded.
 */
export function restoreRecipe(saved: unknown, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): Recipe {
  const start = emptyRecipe(bases, datasets);
  if (!isRecord(saved)) return start;

  const read = { ...start, ...sameTypes(saved, start) };
  if (typeof saved.goal === "string" && Object.hasOwn(GOALS, saved.goal)) read.goal = saved.goal as RecipeGoal;
  if (typeof saved.stockModel === "string") read.stockModel = saved.stockModel;

  const problems = recipeProblems(read, bases, datasets);
  const badBase = Boolean(problems.baseId ?? problems.stockModel);
  const kept = Object.fromEntries(Object.entries(read).filter(([field]) => problems[field] === undefined)) as Partial<Recipe>;
  return {
    ...start,
    ...kept,
    baseId: badBase ? start.baseId : read.baseId,
    stockModel: badBase ? null : read.stockModel,
    datasetId: problems.datasetId ? "" : read.datasetId,
  };
}

/** The saved fields that a recipe has and that hold the same kind of value. The goal and the stock model can be null, so they are read apart. */
function sameTypes(saved: Record<string, unknown>, start: Recipe): Partial<Recipe> {
  const nullable = ["goal", "stockModel"];
  const fields = Object.entries(start).filter(([field, value]) => !nullable.includes(field) && typeof saved[field] === typeof value);
  return Object.fromEntries(fields.map(([field]) => [field, saved[field]])) as Partial<Recipe>;
}
