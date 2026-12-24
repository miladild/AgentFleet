import type {
  ModelLabCompression,
  ModelLabDataset,
  ModelLabReadiness,
  ModelLabTrainingBase,
  ModelLabTrainingEnvironment,
} from "@/wire/modelLab";
import type { Estimate, LabWay, Recipe, RecipeGoal, RecipeSetting } from "./recipe";
import { COMPRESSIONS, RANGES, SETTINGS } from "./recipeSettings";

/*
  The rules of the making part that do not need the screen: the words for a goal and a value, what the last change was and
  what it did to the estimate, which changes would make room on the card, and why Start is off.
*/

/** The keys the recipe and the chosen view are kept under in this browser. */
export const RECIPE_STORAGE_KEY = "agent-fleet.model-lab.recipe.v1";
export const WAY_STORAGE_KEY = "agent-fleet.model-lab.way.v1";

/** The three views, in the order the switch shows them. */
export const WAYS: readonly { value: LabWay; label: string }[] = [
  { value: "guided", label: "Guided" },
  { value: "map", label: "Memory map" },
  { value: "workbench", label: "Workbench" },
];

/** The view a stored value names. A first visit, or a value that is not a view, gives the guided one. */
export function parseWay(stored: string | null): LabWay {
  return WAYS.find((way) => way.value === stored)?.value ?? "guided";
}

/** The recipe a stored text holds, still unchecked, or null when there is none or it cannot be read. */
export function parseSavedRecipe(stored: string | null): unknown {
  if (stored === null) return null;
  try {
    const value: unknown = JSON.parse(stored);
    return typeof value === "object" && !Array.isArray(value) ? value : null;
  } catch {
    return null;
  }
}

/** The goals: how the recipe's sentence says one, and the line under it in the list of choices. */
export const GOALS: readonly { id: RecipeGoal; phrase: string; name: string; about: string }[] = [
  { id: "tone", phrase: "answer the way we do", name: "Answer the way we do", about: "The same tone and length as your own replies." },
  { id: "format", phrase: "write in a fixed format", name: "Write in a fixed format", about: "For example, reports that always have the same parts." },
  { id: "task", phrase: "do one small job well", name: "Do one small job well", about: "For example, writing commit messages or sorting tickets." },
  { id: "try", phrase: "try things out", name: "Just try it out", about: "A short run to see how it all works." },
  { id: "facts", phrase: "know our facts", name: "Know our documents and facts", about: "Teaching is a poor way to do this. Pick it to see why." },
];

/** Why teaching does not store facts, and what to do instead. */
export const FACTS_NOTE =
  "Teaching changes how a model answers, not what it reliably knows. It may mix up facts it was taught. Give a normal model your documents together with the question instead.";

/** The parts of the recipe that are choices rather than settings, with the words the change panel uses for them. */
export type RecipeChoice = "goal" | "base" | "dataset" | "name";
export type RecipePick = RecipeSetting | RecipeChoice;

export const CHOICES: Record<RecipeChoice, { name: string; about: string }> = {
  goal: { name: "The goal", about: "What the model should get better at. It fills in settings that suit the goal, and you can change them afterwards." },
  base: { name: "The starting model", about: "The model that is taught. A larger one is more capable, needs more graphics memory and takes longer." },
  dataset: { name: "Your examples", about: "Questions with the answers you would like. The model learns from these. 200 or more is good; below 50 it may change very little." },
  name: { name: "The name", about: "What your model is called when it is done. It changes nothing about the learning." },
};

export function isSetting(pick: RecipePick): pick is RecipeSetting {
  return pick in SETTINGS;
}

/** The part of a model's id that a person recognises: without the owner in front. */
export function shortModelName(id: string): string {
  const name = id.trim().split("/").pop() ?? "";
  return name === "" ? "a model" : name;
}

/* ---- Settings: their named steps, and a value in words ---- */

export type Step<T> = { value: T; name: string; detail?: string };

export const PACES: readonly Step<number>[] = [
  { value: 0.00005, name: "Gentle", detail: "0.00005" },
  { value: 0.0001, name: "Careful", detail: "0.0001" },
  { value: 0.0002, name: "Normal", detail: "0.0002" },
  { value: 0.0005, name: "Bold", detail: "0.0005" },
];
export const STEP_LIMITS: readonly Step<number>[] = [
  { value: 0, name: "No limit" },
  { value: 10, name: "10 steps" },
  { value: 60, name: "60 steps" },
  { value: 200, name: "200 steps" },
];
export const RANK_STEPS: readonly Step<number>[] = [
  { value: 8, name: "Slim", detail: "8" },
  { value: 16, name: "Normal", detail: "16" },
  { value: 32, name: "Roomy", detail: "32" },
  { value: 64, name: "Large", detail: "64" },
];
/** The lengths the slider stops at. Any other length can be typed. */
export const LENGTH_STOPS = [256, 512, 1024, 2048, 4096, 8192] as const;

/** The stop of the length slider nearest to a typed length. */
export function lengthStop(length: number): number {
  let nearest = 0;
  LENGTH_STOPS.forEach((stop, index) => {
    if (Math.abs(stop - length) < Math.abs(LENGTH_STOPS[nearest] - length)) nearest = index;
  });
  return nearest;
}

/** The values most first runs should use. */
export const RECOMMENDED: Pick<Recipe, RecipeSetting> = {
  epochs: RANGES.epochs.start,
  maxSteps: RANGES.maxSteps.start,
  learningRate: RANGES.learningRate.start,
  maxSeqLength: RANGES.maxSeqLength.start,
  loraRank: 16,
  batchSize: RANGES.batchSize.start,
  compression: "q4_k_m",
  includeBaseline: true,
};

/** 0.00005 as "0.00005": JavaScript would write 5e-5. */
export function plainNumber(value: number): string {
  return value.toLocaleString("en-US", { maximumFractionDigits: 10 });
}

/** A number as it stands in a text box: no grouping, no exponent. */
export function fieldNumber(value: number): string {
  return value.toLocaleString("en-US", { maximumFractionDigits: 10, useGrouping: false });
}

/** The number a person typed, or null when the text is not a plain number. */
export function readNumber(text: string): number | null {
  const trimmed = text.trim();
  return /^(\d+\.?\d*|\.\d+)$/.test(trimmed) ? Number(trimmed) : null;
}

const compressionName = (id: ModelLabCompression) => COMPRESSIONS.find((entry) => entry.id === id)?.name ?? id;

/** One setting's value in words, such as "3 times" or "no limit". */
export function settingValue(setting: RecipeSetting, recipe: Recipe): string {
  switch (setting) {
    case "epochs":
      return recipe.epochs === 1 ? "once" : `${plainNumber(recipe.epochs)} times`;
    case "maxSteps":
      return recipe.maxSteps === 0 ? "no limit" : `${plainNumber(recipe.maxSteps)} steps`;
    case "learningRate":
      return PACES.find((pace) => pace.value === recipe.learningRate)?.name.toLowerCase() ?? plainNumber(recipe.learningRate);
    case "maxSeqLength":
      return `${plainNumber(recipe.maxSeqLength)} tokens`;
    case "loraRank":
      return RANK_STEPS.find((step) => step.value === recipe.loraRank)?.name.toLowerCase() ?? plainNumber(recipe.loraRank);
    case "batchSize":
      return plainNumber(recipe.batchSize);
    case "compression":
      return compressionName(recipe.compression).toLowerCase();
    case "includeBaseline":
      return recipe.includeBaseline ? "yes" : "no";
  }
}

/* ---- The last change ---- */

/** The recipe before the last change, what the change touched, and when it was made. */
export type LastChange = { before: Recipe; keys: (keyof Recipe)[]; at: number };

/** Changes to the same field this close together are one change: a slider being dragged, a name being typed. */
const SAME_CHANGE_MS = 1200;

export function changedKeys(before: Recipe, after: Recipe): (keyof Recipe)[] {
  return (Object.keys(after) as (keyof Recipe)[]).filter((key) => !Object.is(before[key], after[key]));
}

/** What the last change is after the recipe went from one state to the next. Null when nothing is left to undo. */
export function recordChange(last: LastChange | null, from: Recipe, to: Recipe, at: number): LastChange | null {
  const keys = changedKeys(from, to);
  if (keys.length === 0) return last;
  const goesOn = last !== null && at - last.at < SAME_CHANGE_MS && last.keys.length === keys.length && last.keys.every((key) => keys.includes(key));
  if (!goesOn) return { before: from, keys, at };
  // Dragged back to where it began: nothing changed after all.
  return changedKeys(last.before, to).length === 0 ? null : { ...last, at };
}

const FIELD_CHOICE: Partial<Record<keyof Recipe, RecipeChoice>> = { goal: "goal", baseId: "base", stockModel: "base", datasetId: "dataset", name: "name" };

/** What a change was about: one setting or choice, or null when it touched several. Another goal counts as one choice. */
export function changeSubject(keys: readonly (keyof Recipe)[]): RecipePick | null {
  if (keys.includes("goal")) return "goal";
  const picks = new Set(keys.map((key) => FIELD_CHOICE[key] ?? (key as RecipeSetting)));
  return picks.size === 1 ? [...picks][0] : null;
}

/** One choice's value in words. */
function choiceValue(choice: RecipeChoice, recipe: Recipe, datasets: ModelLabDataset[]): string {
  switch (choice) {
    case "goal":
      return GOALS.find((goal) => goal.id === recipe.goal)?.name.toLowerCase() ?? "no goal";
    case "base":
      return shortModelName(recipe.baseId);
    case "dataset":
      return datasets.find((dataset) => dataset.id === recipe.datasetId)?.name ?? "none";
    case "name":
      return recipe.name === "" ? "no name" : recipe.name;
  }
}

/** The last change in words: its headline and, for a single value, the value before and now. */
export function describeChange(last: LastChange, now: Recipe, datasets: ModelLabDataset[]): { title: string; from: string | null; to: string | null } {
  const subject = changeSubject(last.keys);
  if (subject === null) return { title: "You changed several settings", from: null, to: null };
  const value = (recipe: Recipe) => (isSetting(subject) ? settingValue(subject, recipe) : choiceValue(subject, recipe, datasets));
  const name = isSetting(subject) ? SETTINGS[subject].name : CHOICES[subject].name;
  return { title: `You changed: ${name}`, from: value(last.before), to: value(now) };
}

/** How much a setting asks for, so that two values can be put in order. */
function amount(setting: RecipeSetting, recipe: Recipe): number {
  if (setting === "compression") return COMPRESSIONS.findIndex((entry) => entry.id === recipe.compression);
  if (setting === "includeBaseline") return recipe.includeBaseline ? 1 : 0;
  // No limit is the most steps there can be.
  if (setting === "maxSteps" && recipe.maxSteps === 0) return Infinity;
  return recipe[setting];
}

/** Whether a setting went up or down, or null when it is where it was. */
export function direction(setting: RecipeSetting, before: Recipe, now: Recipe): "more" | "less" | null {
  const from = amount(setting, before);
  const to = amount(setting, now);
  return from === to ? null : to > from ? "more" : "less";
}

/* ---- Figures ---- */

/** Gigabytes as the page writes them: "10.2 GB", "110 GB", "380 MB". */
export function gbText(gb: number): string {
  if (gb >= 100) return `${Math.round(gb)} GB`;
  if (gb >= 0.95) return `${gb.toFixed(1)} GB`;
  return `${Math.round(gb * 100) * 10} MB`;
}

/** Minutes as the page writes them: "about 40 min", "about 2.5 hours". */
export function minutesText(minutes: number): string {
  if (minutes < 1.5) return "about 1 min";
  return minutes < 90 ? `about ${Math.round(minutes)} min` : `about ${(minutes / 60).toFixed(1)} hours`;
}

/** One line of the change panel: a figure now, and how it differs from before the last change. */
export type Effect = { id: "memory" | "time" | "disk" | "file" | "leftOut"; label: string; value: string; note: string | null; better: boolean | null };

/** What the estimate says now, compared with before the last change. A difference that rounds away is not mentioned. */
export function effects(now: Estimate, before: Estimate | null): Effect[] {
  const line = (id: Effect["id"], label: string, read: (estimate: Estimate) => number | null, text: (value: number) => string): Effect[] => {
    const value = read(now);
    if (value === null) return [];
    const old = before === null ? null : read(before);
    const same = old === null || text(old) === text(value);
    return [{ id, label, value: text(value), note: same ? null : `${value > old ? "More" : "Less"} than before (${text(old)})`, better: same ? null : value < old }];
  };
  const file = (estimate: Estimate) => estimate.parts.find((part) => part.id === "file")?.gb ?? null;
  return [
    ...line("memory", "Graphics memory while it learns", (estimate) => estimate.totalGb, gbText),
    ...line("time", "Time in all", (estimate) => estimate.minutes, minutesText),
    ...line("disk", "Room it needs on the disk", (estimate) => estimate.diskGb, gbText),
    ...line("file", "Finished file", file, gbText),
    ...line("leftOut", "Examples left out", (estimate) => estimate.leftOut, plainNumber),
  ];
}

/** The verdict in words, with the figures it rests on. */
export function fitText(estimate: Estimate | null): { short: string; tone: "green" | "amber" | "red" | "plain"; long: string } {
  if (estimate === null) return { short: "Cannot tell if it fits", tone: "plain", long: "The lab has no figures for this choice, so it cannot tell whether it fits." };
  const need = estimate.cardGb === null ? `about ${gbText(estimate.totalGb)}` : `about ${gbText(estimate.totalGb)} of ${plainNumber(estimate.cardGb)} GB`;
  switch (estimate.verdict) {
    case "fits":
      return { short: "Fits", tone: "green", long: `Fits on the graphics card: ${need}.` };
    case "tight":
      return { short: "Tight fit", tone: "amber", long: `A tight fit on the graphics card: ${need}. It can fail when another program uses the card.` };
    case "too-big":
      return { short: "Probably too big", tone: "red", long: `This will probably not fit on the graphics card: ${need}. Learning would stop with an out-of-memory error.` };
    default:
      return { short: "Cannot tell if it fits", tone: "plain", long: `It needs ${need} of graphics memory. The size of your card could not be read.` };
  }
}

/** A change that brings the estimate down to where it fits. */
export type RoomFix = { label: string; patch: Partial<Recipe>; totalGb: number };

/** Changes that would make room on the card, at most three. Only ones the estimate says really help are offered. */
export function roomFixes(recipe: Recipe, bases: ModelLabTrainingBase[], estimateOf: (recipe: Recipe) => Estimate | null): RoomFix[] {
  const now = estimateOf(recipe);
  if (now === null || (now.verdict !== "tight" && now.verdict !== "too-big")) return [];
  const fixes: RoomFix[] = [];
  const tryPatch = (label: string, patch: Partial<Recipe>): boolean => {
    const next = estimateOf({ ...recipe, ...patch });
    const helps = next !== null && (next.verdict === "fits" || (now.verdict === "too-big" && next.verdict === "tight"));
    if (helps) fixes.push({ label, patch, totalGb: next.totalGb });
    return helps;
  };
  for (const length of [...LENGTH_STOPS].reverse()) {
    if (length >= 512 && length < recipe.maxSeqLength && tryPatch(`Shorten the longest example to ${plainNumber(length)} tokens`, { maxSeqLength: length })) break;
  }
  if (recipe.batchSize > 1) tryPatch("Look at one example at a time", { batchSize: 1 });
  if (recipe.loraRank > 16) tryPatch("Use the normal room for what it learns", { loraRank: 16 });
  if (fixes.length === 0) {
    tryPatch("Use smaller settings for all of these", { maxSeqLength: Math.min(recipe.maxSeqLength, 1024), batchSize: 1, loraRank: Math.min(recipe.loraRank, 16) });
  }
  const weights = bases.find((base) => base.id === recipe.baseId)?.size?.weightsB ?? Infinity;
  const smaller = bases
    .filter((base) => base.size && base.size.weightsB < weights && (recipe.stockModel === null))
    .sort((first, second) => (second.size?.weightsB ?? 0) - (first.size?.weightsB ?? 0));
  for (const base of smaller) if (tryPatch(`Use the smaller ${shortModelName(base.id)}`, { baseId: base.id })) break;
  return fixes.slice(0, 3);
}

/* ---- Examples ---- */

/** The dataset to use after the list was read again: one made since then, else the one in use, else the newest when none was. */
export function datasetAfterReload(current: string, before: ModelLabDataset[], after: ModelLabDataset[]): string {
  const added = after.find((dataset) => !before.some((known) => known.id === dataset.id));
  return added?.id ?? (current === "" ? (after[0]?.id ?? "") : current);
}

/** What the lengths say about the examples: how many are used, and how many are too long. Null while that is not known. */
export function lengthsText(estimate: Estimate | null, recipe: Recipe, dataset: ModelLabDataset | undefined): string | null {
  if (!dataset || !estimate || estimate.leftOut === null) return null;
  if (estimate.leftOut === 0) return `All ${plainNumber(dataset.examples)} examples are short enough to be used.`;
  const verb = estimate.leftOut === 1 ? "is" : "are";
  return `${plainNumber(estimate.leftOut)} of ${plainNumber(dataset.examples)} examples ${verb} longer than ${plainNumber(recipe.maxSeqLength)} tokens and ${verb} left out.`;
}

/* ---- Start ---- */

/** Where the ready checks are. "unknown" also stands for a backend that does not have them: the start then decides. */
export type ReadyState =
  | { status: "idle" | "unknown" }
  | { status: "checking"; last: ModelLabReadiness | null }
  | { status: "known"; readiness: ModelLabReadiness };

/** Why Start is off, in words, or null when it can be pressed. The first thing a person can act on comes first. */
export function startBlock(input: {
  learning: boolean;
  busyReason: string | null;
  environment: ModelLabTrainingEnvironment;
  problems: Partial<Record<string, string>>;
  ready: ReadyState;
}): string | null {
  if (input.learning) return "A model is being made right now. You can start this one when it has finished.";
  if (input.busyReason !== null) return input.busyReason;
  if (!input.environment.ready) return "The training engine is not ready on this computer.";
  const problems = problemList(input.problems);
  if (problems.length > 0) return problems.length === 1 ? problems[0] : `${problems.length} things in the recipe need your attention.`;
  if (input.ready.status === "checking") return "Checking that everything is ready...";
  if (input.ready.status === "known" && !input.ready.readiness.ready) {
    const failed = input.ready.readiness.checks.filter((check) => !check.ok);
    return failed.length === 1 ? failed[0].text : failed.length === 0 ? "The lab is not ready yet." : `${failed.length} things are not in order yet.`;
  }
  return null;
}

/** The problems of a recipe as messages, each once. */
export function problemList(problems: Partial<Record<string, string>>): string[] {
  return [...new Set(Object.values(problems).filter((text): text is string => typeof text === "string" && text !== ""))];
}

/** The training engine in a few words, for the line that opens its box. Undefined: not read yet. */
export function engineState(environment: ModelLabTrainingEnvironment | undefined): { text: string; tone: "green" | "amber" | "plain"; trouble: boolean } {
  if (environment === undefined) return { text: "checking", tone: "plain", trouble: false };
  if (environment.ready) return { text: "ready", tone: "green", trouble: false };
  switch (environment.runtime?.state) {
    case "missing":
      return { text: "not installed", tone: "amber", trouble: true };
    case "broken":
      return { text: "broken", tone: "amber", trouble: true };
    case "installing":
      return { text: "being updated", tone: "amber", trouble: true };
    default:
      return { text: "not ready", tone: "amber", trouble: true };
  }
}
