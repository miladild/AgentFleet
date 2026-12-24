import type { ModelLabTrainingBase } from "@/wire/modelLab";
import type { Estimate, Recipe, RecipeGoal } from "./recipe";
import { type Strength, TINY_BELOW_B, weightsOf } from "./recipeModel.ts";
import { RANGES } from "./recipeSettings.ts";

/* The words and small sums of the guided view that do not need the screen. */

export const GOAL_WORDS: Record<RecipeGoal, { name: string; about: string; meaning: string }> = {
  tone: {
    name: "Answer the way we do",
    about: "The same tone, length and layout as your own replies.",
    meaning: "Teaching is good at this. Around 200 good replies are usually enough to notice it.",
  },
  format: {
    name: "Always answer in the same form",
    about: "For example a fixed list, a table or a short report.",
    meaning: "Teaching is good at this. Every example should have exactly the form you want back.",
  },
  task: {
    name: "Get good at one small job",
    about: "For example writing commit messages or sorting tickets.",
    meaning: "This works well when the job is narrow, and the examples show the hard cases too.",
  },
  try: {
    name: "Just try it out",
    about: "The smallest model and a short run, with nothing to lose.",
    meaning: "It is done soonest. The answers will not be good: this is for seeing how it all works.",
  },
  facts: {
    name: "Know our documents and facts",
    about: "Teaching is a poor way to do this. Pick it to see why, and what works better.",
    meaning: "",
  },
};

/** The order in which the goals are offered: the one that needs a second thought comes last. */
export const GOAL_ORDER: readonly RecipeGoal[] = ["tone", "format", "task", "try", "facts"];

export const STRENGTH_WORDS: Record<Strength, { name: string; about: string; cost: string }> = {
  gentle: { name: "Gentle", about: "Twice through your examples, in small steps. The model stays close to what it was.", cost: "Shortest, and lightest on memory." },
  normal: { name: "Normal", about: "Three times through your examples, in normal steps. A clear change, with little risk.", cost: "Between the other two in time and memory." },
  thorough: {
    name: "Thorough",
    about: "Four times, with more room to learn. It follows your examples closely, and may start to repeat them word for word.",
    cost: "Longest, and needs a little more memory.",
  },
};

/** The readable name of a base model: "owner/Some-Model-4B" becomes "Some Model 4B". */
export function baseName(id: string): string {
  return (id.trim().split("/").pop() ?? "").replaceAll("-", " ");
}

/** What a base means for quality, time and memory, by its size; the lab's own note when the size is not known. */
export function baseMeaning(base: ModelLabTrainingBase): string {
  const weights = weightsOf(base);
  if (weights === null) return base.note;
  if (weights < TINY_BELOW_B) return "Tiny. For trying the whole path quickly, not for real work. Needs very little memory.";
  if (weights < 6) return "Quick to teach and quick to answer. A good first choice, and light on memory.";
  if (weights < 9) return "Understands more, takes longer to teach, and needs clearly more memory.";
  return "The most capable kind here. Slowest to teach, and it needs the most memory.";
}

/** "about 35 min" or "about 2.5 hours". */
export function minutesText(minutes: number): string {
  if (minutes < 1.5) return "about 1 min";
  return minutes < 90 ? `about ${Math.round(minutes)} min` : `about ${(minutes / 60).toFixed(1)} hours`;
}

/** "7.1 GB", or "53 GB" once the decimals stop mattering. */
export function gbText(gb: number): string {
  return `${gb >= 20 ? Math.round(gb).toLocaleString("en-US") : Number(gb.toFixed(1))} GB`;
}

export type EstimateWords = { tone: "good" | "warn" | "bad" | "plain"; verdict: string; memory: string; time: string; disk: string; diskShort: boolean };

/** The estimate in words. */
export function estimateWords(estimate: Estimate): EstimateWords {
  const { verdict, totalGb, cardGb, minutes, diskGb, freeDiskGb } = estimate;
  const [tone, text] = VERDICTS[verdict];
  const diskShort = freeDiskGb !== null && diskGb > freeDiskGb;
  return {
    tone,
    verdict: text,
    memory: cardGb === null ? `about ${gbText(totalGb)} of graphics memory` : `about ${gbText(totalGb)} of ${gbText(cardGb)} graphics memory`,
    time: minutesText(minutes),
    disk: `about ${gbText(diskGb)} of disk space${freeDiskGb === null ? "" : diskShort ? `, but only ${gbText(freeDiskGb)} is free` : `, ${gbText(freeDiskGb)} is free`}`,
    diskShort,
  };
}

const VERDICTS: Record<Estimate["verdict"], [EstimateWords["tone"], string]> = {
  fits: ["good", "Fits"],
  tight: ["warn", "Tight fit"],
  "too-big": ["bad", "Will probably not fit"],
  unknown: ["plain", "Cannot tell whether it fits"],
};

/** Examples of similar length. `upTo` is null for the ones that are longer than any limit. */
export type LengthGroup = { upTo: number | null; count: number; leftOut: number };

const GROUP_ENDS = [256, 512, 1024, 2048, 4096, RANGES.maxSeqLength.max] as const;

/** How many examples have which length, and how many of each group are longer than the limit. */
export function lengthGroups(lengths: readonly number[], limit: number): LengthGroup[] {
  let from = -1;
  const groups: LengthGroup[] = [...GROUP_ENDS, null].map((upTo) => {
    const inside = lengths.filter((length) => length > from && (upTo === null || length <= upTo));
    from = upTo ?? from;
    return { upTo, count: inside.length, leftOut: countLeftOut(inside, limit) };
  });
  return groups.filter((group) => group.upTo !== null || group.count > 0);
}

/** The examples that are longer than the longest allowed one: the trainer leaves them out completely. */
export function countLeftOut(lengths: readonly number[], limit: number): number {
  return lengths.filter((length) => length > limit).length;
}

/** The limit that lets in as many examples as possible, when it is higher than the present one and brings any back. */
export function limitForAll(lengths: readonly number[], limit: number): { limit: number; leftOut: number } | null {
  const longest = lengths.reduce((most, length) => Math.max(most, length), 0);
  const wanted = Math.min(RANGES.maxSeqLength.max, Math.ceil(longest / 256) * 256);
  const leftOut = countLeftOut(lengths, wanted);
  return wanted > limit && leftOut < countLeftOut(lengths, limit) ? { limit: wanted, leftOut } : null;
}

/** A change that needs less graphics memory, and what it costs. */
export type RoomIdea = { text: string; cost: string; patch: Partial<Recipe> };

/** Ways to make room on the card, the least painful first. How much each one saves shows in the estimate once it is picked. */
export function roomIdeas(recipe: Recipe, bases: ModelLabTrainingBase[], lengths: readonly number[] | null): RoomIdea[] {
  const ideas: RoomIdea[] = [];
  if (recipe.batchSize > 1) ideas.push({ text: "Look at one example at a time", cost: "It takes longer. The result is about the same.", patch: { batchSize: 1 } });

  const shorter = Math.max(512, Math.ceil(recipe.maxSeqLength / 512) * 256);
  const lost = lengths === null ? 0 : countLeftOut(lengths, shorter) - countLeftOut(lengths, recipe.maxSeqLength);
  const someStay = lengths === null || countLeftOut(lengths, shorter) < lengths.length;
  if (shorter < recipe.maxSeqLength && someStay) {
    const cost = lengths === null ? "Longer examples are left out." : lost === 0 ? "No further example is left out." : `Leaves out ${lost} more ${lost === 1 ? "example" : "examples"}.`;
    ideas.push({ text: `Shorten the longest example to ${shorter.toLocaleString("en-US")} tokens`, cost, patch: { maxSeqLength: shorter } });
  }

  if (recipe.loraRank > 16) ideas.push({ text: "Give it the normal room to learn", cost: "Enough for most goals.", patch: { loraRank: 16 } });

  const smaller = smallerBase(recipe, bases);
  if (smaller) ideas.push({ text: `Start from the smaller ${baseName(smaller.id)}`, cost: "It understands a little less, and learns faster.", patch: { baseId: smaller.id } });
  return ideas;
}

/** The next smaller listed base that is still good enough for work, or null. */
function smallerBase(recipe: Recipe, bases: ModelLabTrainingBase[]): ModelLabTrainingBase | null {
  const picked = bases.find((base) => base.id === recipe.baseId);
  const weights = picked && recipe.stockModel === null ? weightsOf(picked) : null;
  if (weights === null) return null;
  const smaller = bases.filter((base) => {
    const other = weightsOf(base);
    return other !== null && other < weights && other >= TINY_BELOW_B;
  });
  return smaller.reduce<ModelLabTrainingBase | null>((best, base) => (best === null || (weightsOf(base) ?? 0) > (weightsOf(best) ?? 0) ? base : best), null);
}

/** A typed number: digits with an optional fraction. Null for anything else. */
export function parseNumber(text: string): number | null {
  const trimmed = text.trim();
  return /^(\d+\.?\d*|\.\d+)$/.test(trimmed) ? Number(trimmed) : null;
}

/** A number as somebody would type it: small ones without an exponent. */
export function numberText(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(10).replace(/0+$/, "");
}
