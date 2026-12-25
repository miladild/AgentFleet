import type { ModelLabCompression, ModelLabHardware, ModelLabModelSize, ModelLabTrainingBase } from "@/wire/modelLab";
import type { Estimate, FitVerdict, MemoryPart, Recipe } from "./recipe";

/*
  What a recipe needs in memory, time and disk space, worked out in the browser so that every slider answers at once.
  Every figure is an estimate that no run has confirmed. GB means 10^9 bytes, compared directly with the stated size of the card.
  The backend refuses a run that is larger than the card by the same figures for the learning and the copy (ModelLabCardNeed.cs).
*/

/** Kept free on the graphics card for the screen, the driver and other programs. */
export const SPARE_GB = 1.2;
/** What the system and other programs take of the normal memory. */
export const SYSTEM_RAM_GB = 6;
/** The lab does not start with less free disk space than this, however small the model is. */
export const LEAST_DISK_GB = 20;

/** Shares of the card above which the fit is called tight, and too big. */
const TIGHT_SHARE = 0.85;
const TOO_BIG_SHARE = 0.95;

/** Bytes for each weight: while learning, in the download, at full size, and in the finished file. */
const LEARNING_BYTES = 0.65;
const DOWNLOAD_BYTES = 2.65;
const FULL_BYTES = 2;
const FILE_BYTES: Record<ModelLabCompression, number> = { q4_k_m: 0.61, q5_k_m: 0.71, q8_0: 1.06 };

/** What the time is worked out for while nobody knows how many examples there are and how long. */
export const ASSUMED_EXAMPLES = 200;
export const ASSUMED_LENGTH = 500;

/** The lengths a person can pick for the longest example. */
export const LENGTH_STEPS = [256, 512, 1024, 2048, 4096, 8192] as const;
/** Shorter than this, hardly any real example is left. */
const SHORTEST_ADVICE = 512;

/** Assumed speeds in GB for each second, and the fixed time for each word piece, while a model answers. */
export const CARD_SPEED = 300;
export const RAM_SPEED = 45;
const SECONDS_PER_TOKEN = 0.004;

type LearningParts = { model: number; learned: number; working: number; parked: number; total: number };

/** The parts of the learning run in GB. The total is what lies on the card; the parked results lie in normal memory. */
export function learningParts(recipe: Pick<Recipe, "loraRank" | "batchSize" | "maxSeqLength">, size: ModelLabModelSize): LearningParts {
  const model = size.weightsB * LEARNING_BYTES;
  const learned = (recipe.loraRank * size.loraWidths * size.layers * 10) / 1e9;
  const working = 1 + recipe.batchSize * (recipe.maxSeqLength / 2048) * 0.9 * (size.width / 4096);
  const parked = (recipe.batchSize * recipe.maxSeqLength * size.width * 2 * size.layers) / 1e9;
  return { model, learned, working, parked, total: model + learned + working + SPARE_GB };
}

/** The size of one finished model file in GB. */
export function finishedFileGb(size: ModelLabModelSize, compression: ModelLabCompression): number {
  return size.weightsB * FILE_BYTES[compression];
}

export function fitVerdict(totalGb: number, cardGb: number | null): FitVerdict {
  if (cardGb === null) return "unknown";
  const share = totalGb / cardGb;
  if (share > TOO_BIG_SHARE) return "too-big";
  return share > TIGHT_SHARE ? "tight" : "fits";
}

/** The estimate for a recipe. Null while no model is chosen, for a model without figures, and while a setting is not a number. */
export function estimate(
  recipe: Recipe,
  bases: ModelLabTrainingBase[],
  hardware: ModelLabHardware | null,
  lengths: number[] | null,
): Estimate | null {
  const size = bases.find((base) => base.id === recipe.baseId)?.size;
  if (!size) return null;
  const settings = [recipe.epochs, recipe.maxSteps, recipe.maxSeqLength, recipe.loraRank, recipe.batchSize];
  if (!settings.every(Number.isFinite)) return null;

  const learning = learningParts(recipe, size);
  const files = finishedFileGb(size, recipe.compression) * (recipe.includeBaseline ? 2 : 1);
  const download = size.weightsB * DOWNLOAD_BYTES;
  const parts: MemoryPart[] = [
    { id: "model", place: "card", label: "The model", gb: learning.model, setting: "base" },
    { id: "learned", place: "card", label: "The learned part", gb: learning.learned, setting: "loraRank" },
    { id: "working", place: "card", label: "Working space", gb: learning.working, setting: "maxSeqLength" },
    { id: "spare", place: "card", label: "Kept free", gb: SPARE_GB, setting: null },
    { id: "parked", place: "ram", label: "Parked notes", gb: learning.parked, setting: "maxSeqLength" },
    { id: "download", place: "ssd", label: "Downloaded original", gb: download, setting: "base" },
    {
      id: "file",
      place: "ssd",
      label: recipe.includeBaseline ? "Finished model and untouched copy" : "Finished model",
      gb: files,
      setting: "compression",
    },
  ];
  const cardGb = hardware?.cardGb ?? null;
  const freeDiskGb = hardware?.freeDiskGb ?? null;
  const diskGb = download + size.weightsB * FULL_BYTES + files;
  const leftOut = lengths === null ? null : lengths.filter((length) => length > recipe.maxSeqLength).length;

  return {
    parts,
    totalGb: learning.total,
    cardGb,
    verdict: fitVerdict(learning.total, cardGb),
    minutes: minutes(recipe, size, lengths),
    diskGb,
    freeDiskGb,
    leftOut,
    copyTooBig: copyWarning(recipe, size, cardGb) !== null,
    warnings: [
      copyWarning(recipe, size, cardGb),
      examplesWarning(recipe, lengths, leftOut),
      diskWarning(diskGb, freeDiskGb),
    ].filter((text) => text !== null),
  };
}

/** Learning time, plus loading and writing the file: once for the taught model and once more for the untouched copy. */
function minutes(recipe: Recipe, size: ModelLabModelSize, lengths: number[] | null): number {
  const all = lengths ?? Array<number>(ASSUMED_EXAMPLES).fill(Math.min(ASSUMED_LENGTH, recipe.maxSeqLength));
  const used = all.filter((length) => length <= recipe.maxSeqLength);
  const tokens = used.reduce((sum, length) => sum + length, 0);
  // The runner corrects the model after about eight examples, whatever the number that lies on the card at once.
  const examplesPerStep = recipe.batchSize * Math.max(1, Math.floor(8 / recipe.batchSize));
  const stepsPerPass = Math.ceil(used.length / examplesPerStep);
  const passes = recipe.maxSteps > 0 && stepsPerPass > 0 ? recipe.maxSteps / stepsPerPass : recipe.epochs;
  const learning = (tokens * passes) / size.tokensPerSecond / 60;
  const loadAndExport = 0.5 + size.weightsB * 0.25 + 1 + size.weightsB * 0.7;
  return learning + loadAndExport * (recipe.includeBaseline ? 2 : 1);
}

function copyWarning(recipe: Recipe, size: ModelLabModelSize, cardGb: number | null): string | null {
  const copyGb = size.weightsB * FULL_BYTES;
  if (!recipe.includeBaseline || cardGb === null || copyGb < cardGb) return null;
  return `The untouched copy is not compressed while it is made: about ${whole(copyGb)} GB, and the graphics card has ${whole(cardGb)} GB. The lab does not start a run with it. Leave the copy out.`;
}

function examplesWarning(recipe: Recipe, lengths: number[] | null, leftOut: number | null): string | null {
  if (lengths === null || leftOut === null)
    return `The lengths of your examples are not known yet. The time is a guess for ${ASSUMED_EXAMPLES} examples of ${ASSUMED_LENGTH} tokens each.`;
  if (lengths.length === 0) return "There are no examples to learn from.";
  if (leftOut === 0) return null;
  const limit = `longer than ${recipe.maxSeqLength.toLocaleString("en-US")} tokens`;
  if (leftOut === lengths.length) return `Every example is ${limit}, so nothing is left to learn from.`;
  return `${leftOut} of ${lengths.length} examples ${leftOut === 1 ? "is" : "are"} ${limit} and will be left out.`;
}

function diskWarning(diskGb: number, freeDiskGb: number | null): string | null {
  const needed = Math.max(LEAST_DISK_GB, diskGb);
  if (freeDiskGb === null || freeDiskGb >= needed) return null;
  return `There is too little room on the disk: this needs about ${Math.ceil(needed)} GB, and ${Math.floor(freeDiskGb)} GB is free.`;
}

function whole(gb: number): string {
  return String(Math.round(gb * 10) / 10);
}

/** A change of the recipe that makes room on the card, and what the card then holds. */
export type WayToFit = { label: string; patch: Partial<Recipe>; totalGb: number };

/** Up to three changes that really bring the recipe under the limit. Empty when it fits already, or when only a smaller model helps. */
export function waysToFit(recipe: Recipe, size: ModelLabModelSize, cardGb: number | null): WayToFit[] {
  const now = fitVerdict(learningParts(recipe, size).total, cardGb);
  if (now === "fits" || now === "unknown") return [];
  const way = (label: string, patch: Partial<Recipe>): WayToFit => ({ label, patch, totalGb: learningParts({ ...recipe, ...patch }, size).total });
  const verdict = (entry: WayToFit) => fitVerdict(entry.totalGb, cardGb);
  // A comfortable fit is what the advice aims for. A tight one is offered only when the recipe does not fit at all.
  const best = (ways: WayToFit[]) => {
    const good = ways.filter((entry) => verdict(entry) === "fits");
    return good.length > 0 || now === "tight" ? good : ways.filter((entry) => verdict(entry) === "tight");
  };

  const shorter = LENGTH_STEPS.filter((step) => step >= SHORTEST_ADVICE && step < recipe.maxSeqLength)
    .reverse()
    .map((step) => way(`Shorten the longest example to ${step.toLocaleString("en-US")} tokens`, { maxSeqLength: step }));
  const single = [
    ...best(shorter).slice(0, 1),
    ...best(recipe.batchSize > 1 ? [way("Put one example at a time on the card", { batchSize: 1 })] : []),
    ...best(recipe.loraRank > 16 ? [way("Use the normal room for what it learns", { loraRank: 16 })] : []),
  ];
  if (single.length > 0) return single;
  return best([
    way("Use smaller settings for all three", {
      maxSeqLength: Math.min(recipe.maxSeqLength, 1024),
      batchSize: 1,
      loraRank: Math.min(recipe.loraRank, 16),
    }),
  ]).filter((entry) => entry.totalGb < learningParts(recipe, size).total);
}

/** Where a finished model sits while it answers: all on the card, split with normal memory, too big for both, or not known. */
export type AnsweringFit = "card" | "split" | "too-big" | "unknown";

export type AnsweringPicture = {
  parts: MemoryPart[];
  fit: AnsweringFit;
  layers: number;
  layersOnCard: number;
  fileGb: number;
  conversationGb: number;
  /** Null when it cannot be told, or when the model does not fit at all. */
  tokensPerSecond: number | null;
};

/**
 * The finished model while it answers, for a context of so many tokens. Ollama fills the card with whole layers and puts the
 * rest in normal memory; the conversation memory of a layer goes where the layer goes.
 */
export function answering(
  compression: ModelLabCompression,
  size: ModelLabModelSize,
  hardware: ModelLabHardware | null,
  contextTokens: number,
): AnsweringPicture {
  const fileGb = finishedFileGb(size, compression);
  const conversationGb = (size.contextBytesPerToken * contextTokens) / 1e9;
  const needed = fileGb + conversationGb;
  const cardGb = hardware?.cardGb ?? null;
  const ramGb = hardware?.ramGb ?? null;

  const room = cardGb === null ? needed : Math.max(0, cardGb * TOO_BIG_SHARE - SPARE_GB);
  const layersOnCard = room >= needed ? size.layers : Math.floor(room / (needed / size.layers));
  const cardShare = layersOnCard / size.layers;
  const inRam = needed * (1 - cardShare);

  let fit: AnsweringFit = "split";
  if (cardGb === null) fit = "unknown";
  else if (cardShare === 1) fit = "card";
  else if (ramGb === null) fit = "unknown";
  else if (inRam > ramGb - SYSTEM_RAM_GB) fit = "too-big";

  const seconds = SECONDS_PER_TOKEN + (needed * cardShare) / CARD_SPEED + inRam / RAM_SPEED;
  const parts: MemoryPart[] = [
    { id: "file", place: "card", label: cardShare < 1 ? `${layersOnCard} of ${size.layers} layers of the model` : "The finished model", gb: fileGb * cardShare, setting: "compression" },
    { id: "conversation", place: "card", label: "Conversation memory", gb: conversationGb * cardShare, setting: null },
    { id: "spare", place: "card", label: "Kept free", gb: SPARE_GB, setting: null },
    { id: "file", place: "ram", label: cardShare > 0 ? "The rest of the model" : "The finished model", gb: fileGb * (1 - cardShare), setting: "compression" },
    { id: "conversation", place: "ram", label: cardShare > 0 ? "Conversation memory, the rest" : "Conversation memory", gb: conversationGb * (1 - cardShare), setting: null },
    { id: "file", place: "ssd", label: "The finished file", gb: fileGb, setting: "compression" },
  ];
  return {
    parts: parts.filter((part) => part.gb > 0),
    fit,
    layers: size.layers,
    layersOnCard,
    fileGb,
    conversationGb,
    tokensPerSecond: fit === "card" || fit === "split" ? 1 / seconds : null,
  };
}
