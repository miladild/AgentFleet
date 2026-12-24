import type { ModelLabHardware } from "@/wire/modelLab";
import type { AnsweringPicture } from "./estimateModel.ts";
import { gbText, minutesText } from "./figures.ts";
import type { ActiveRun, Estimate, MemoryPart, MemoryPlace, Recipe, RecipeSetting } from "./recipe";

/* The words and the measures of the memory map that do not need the screen. */

/** The two pictures. They are never mixed: a model that learns and a model that answers hold different things. */
export type MapMode = "learn" | "answer";

export const PLACES: readonly { id: MemoryPlace; name: string; term: string; about: string }[] = [
  { id: "card", name: "Graphics card", term: "graphics memory, VRAM", about: "Very fast, and there is little of it." },
  { id: "ram", name: "Normal memory", term: "RAM", about: "The computer's own memory. More room, several times slower." },
  { id: "ssd", name: "Disk", term: "SSD", about: "Plenty of room, far slower again. Files stay here when the computer is off." },
];

/** What a part is, for somebody who hears of it for the first time. */
export const PART_ABOUT: Record<MemoryPart["id"], string> = {
  model: "Everything the model already knows, squeezed so that it fits. It is read in every step but not changed.",
  learned: "A small addition to the model. This is the only thing that changes while it learns.",
  working: "Room for the examples it is looking at and for working out each correction.",
  spare: "For your screen, the driver and other programs. Nothing in the recipe changes it.",
  parked: "In-between results that the training program moves here by itself to save graphics memory.",
  conversation: "What it keeps in mind of the current conversation. It grows with how much it can read at once.",
  download: "The full-size model from the internet. It is kept, so the next run starts sooner.",
  file: "The compressed file that answers your questions later.",
};

/** The block colours: one for each kind of content, the same on every shelf. */
export type BlockColour = "model" | "learned" | "working" | "conversation" | "spare";

export function blockColour(id: MemoryPart["id"]): BlockColour {
  if (id === "download" || id === "file") return "model";
  return id === "parked" ? "working" : id;
}

/** A part can lie on two shelves at once, so its place belongs to its name. */
export function partKey(part: MemoryPart): string {
  return `${part.id}-${part.place}`;
}

/** The settings that change the size of a part, the strongest one first. */
export function partSettings(part: MemoryPart, mode: MapMode): RecipeSetting[] {
  if (part.setting === null || part.setting === "base") return [];
  if (part.id === "working" || part.id === "parked") return ["maxSeqLength", "batchSize"];
  if (part.id === "file" && mode === "learn") return ["compression", "includeBaseline"];
  return [part.setting];
}

export type Shelf = {
  id: MemoryPlace;
  name: string;
  term: string;
  about: string;
  parts: MemoryPart[];
  usedGb: number;
  /** What the shelf can hold: the size of the card and the memory, the free space of the disk. Null when it could not be read. */
  holdsGb: number | null;
  over: boolean;
  /** The amount that fills the whole width of the bar. */
  scaleGb: number;
  /** Whether the end of the shelf is near enough to be drawn on that bar. */
  showsLimit: boolean;
};

/** The three shelves with their parts. `diskGb` is what the disk needs at the busiest moment, when that is more than its parts. */
export function shelves(parts: MemoryPart[], hardware: ModelLabHardware | null, diskGb = 0): Shelf[] {
  const holds: Record<MemoryPlace, number | null> = {
    card: hardware?.cardGb ?? null,
    ram: hardware?.ramGb ?? null,
    ssd: hardware?.freeDiskGb ?? null,
  };
  return PLACES.map((place) => {
    const own = parts.filter((part) => part.place === place.id);
    const sum = own.reduce((total, part) => total + part.gb, 0);
    const usedGb = place.id === "ssd" ? Math.max(sum, diskGb) : sum;
    const holdsGb = holds[place.id];
    // The free space of a disk is mostly so large that the files would be a hair on the bar, so its end shows only when it is near.
    const showsLimit = holdsGb !== null && (place.id !== "ssd" || (usedGb > 0 && holdsGb < usedGb * 2));
    const widest = showsLimit ? Math.max(usedGb, holdsGb) : usedGb;
    return { ...place, parts: own, usedGb, holdsGb, over: holdsGb !== null && usedGb > holdsGb, scaleGb: Math.max(widest, 0.001) * 1.04, showsLimit };
  });
}

/** The words at the right of a shelf: what lies there and what it can hold. */
export function shelfAmount(shelf: Shelf): string {
  const used = shelf.parts.length > 0 ? `about ${gbText(shelf.usedGb)}` : null;
  if (shelf.id === "ssd") {
    const free = shelf.holdsGb === null ? "free space not known" : `${gbText(shelf.holdsGb)} free`;
    return used === null ? free : `${used} needed, ${free}`;
  }
  if (shelf.holdsGb === null) return used === null ? "size not known" : `${used}, size not known`;
  return used === null ? gbText(shelf.holdsGb) : `${used} of ${gbText(shelf.holdsGb)}`;
}

export type Tone = "good" | "warn" | "bad" | "plain";
export type Verdict = { tone: Tone; title: string; text: string };

export function learningVerdict(estimate: Estimate | null, modelChosen: boolean): Verdict {
  if (estimate === null) {
    return modelChosen
      ? { tone: "plain", title: "We cannot tell for this model.", text: "The lab has no figures for it, so it cannot work out the memory and the time. You can still start it." }
      : { tone: "plain", title: "Choose a model first.", text: "Then you see here where its parts go." };
  }
  const time = `Learning takes ${minutesText(estimate.minutes)} in all.`;
  const needs = `about ${gbText(estimate.totalGb)}`;
  if (estimate.cardGb === null)
    return { tone: "plain", title: `We cannot tell if it fits: it needs ${needs}.`, text: `The size of your graphics card could not be read. ${time}` };
  const share = `${needs} of ${gbText(estimate.cardGb)}`;
  if (estimate.verdict === "too-big")
    return { tone: "bad", title: `This will probably not fit: ${share}.`, text: "Learning would stop because the graphics card is full." };
  if (estimate.verdict === "tight")
    return { tone: "warn", title: `This is a tight fit: ${share}.`, text: `It can fail if another program uses the graphics card. ${time}` };
  if (estimate.verdict === "fits" && estimate.copyTooBig)
    return { tone: "warn", title: "The learning fits, but the untouched copy may not.", text: `Learning needs ${share}. ${time}` };
  return { tone: "good", title: `Fits: ${share}.`, text: time };
}

export function answeringVerdict(picture: AnsweringPicture | null, modelChosen: boolean): Verdict {
  if (picture === null) {
    return modelChosen
      ? { tone: "plain", title: "We cannot tell for this model.", text: "The lab has no figures for it, so it cannot work out where its parts go." }
      : { tone: "plain", title: "Choose a model first.", text: "Then you see here where its parts go." };
  }
  const needs = gbText(picture.fileGb + picture.conversationGb);
  if (picture.fit === "unknown")
    return { tone: "plain", title: `We cannot tell where it fits: it needs about ${needs}.`, text: "The size of your graphics card or memory could not be read." };
  if (picture.fit === "too-big")
    return { tone: "bad", title: "This is too big for this computer.", text: `It needs about ${needs}, more than the graphics card and the normal memory have free together.` };
  const speed = speedText(picture.tokensPerSecond ?? 0);
  if (picture.fit === "card")
    return { tone: "good", title: "All of it fits on the graphics card.", text: `This is the fastest it gets: ${speed}.` };
  return {
    tone: "warn",
    title:
      picture.layersOnCard === 0
        ? "It does not fit on the graphics card."
        : `Only a part fits on the graphics card: ${picture.layersOnCard} of ${picture.layers} layers.`,
    text: `The rest goes in normal memory, and that slows it down: ${speed}.`,
  };
}

/** A speed as a person feels it. A token is about three quarters of a word. */
export function speedText(tokensPerSecond: number): string {
  const words = tokensPerSecond * 0.75;
  const amount = words >= 10 ? Math.round(words) : words.toFixed(1).replace(/\.0$/, "");
  const feel =
    tokensPerSecond >= 25
      ? "faster than you can read"
      : tokensPerSecond >= 8
        ? "about as fast as you read"
        : tokensPerSecond >= 2
          ? "slow, you will wait for it"
          : "too slow for a chat";
  return `about ${amount} words a second, ${feel}`;
}

/** What a running job does now, and the blocks it uses for that. */
export type Activity = { text: string; inUse: ReadonlySet<string> };

/** Whether the running job makes what the recipe describes, so that the recipe's blocks are the job's blocks too. */
export function isRunOf(active: ActiveRun, recipe: Recipe): boolean {
  const { settings } = active;
  return (
    active.baseModel === recipe.baseId &&
    settings !== null &&
    (["maxSeqLength", "loraRank", "batchSize", "compression", "includeBaseline"] as const).every((key) => settings[key] === recipe[key])
  );
}

/** The untouched copy never lies on the shelves as a learning model does, so only its files are marked. */
export function activity(active: ActiveRun | null): Activity | null {
  if (active === null) return null;
  const now = (text: string, ...inUse: string[]): Activity => ({ text, inUse: new Set(inUse) });
  const copy = active.run?.kind === "baseline";
  switch (active.stage) {
    case "starting":
      return now("Getting ready.");
    case "loading":
      return copy
        ? now("Loading the original for the untouched copy. It is not compressed for this, so the blocks on the card do not apply yet.", "download-ssd")
        : now("Loading the model from the disk to the graphics card.", "download-ssd", "model-card");
    case "training":
      return now("Learning from your examples.", "model-card", "learned-card", "working-card", "parked-ram");
    case "saving":
      return now("Saving what it learned.", "learned-card");
    case "exporting":
      return copy ? now("Making the untouched copy.", "file-ssd") : now("Joining the model and what it learned, and compressing them.", "file-ssd");
    case "registering":
      return now(copy ? "Adding the untouched copy to your models." : "Adding the finished model to your models.", "file-ssd");
    case "done":
      return null;
  }
}

/** The context sizes that can be tried out in the answering picture, in tokens. */
export const CONTEXT_STEPS = [4096, 8192, 16384, 32768, 65536, 131072] as const;
export const CONTEXT_START = 16384;

/** A context size in pages of about 500 words. */
export function contextText(tokens: number): string {
  return `${tokens.toLocaleString("en-US")} tokens, about ${Math.round((tokens * 0.75) / 500)} pages`;
}

/** The step nearest to a value, for a slider that knows only its steps. */
export function nearestStep(steps: readonly number[], value: number): number {
  return steps.reduce((best, step, index) => (Math.abs(step - value) < Math.abs(steps[best] - value) ? index : best), 0);
}
