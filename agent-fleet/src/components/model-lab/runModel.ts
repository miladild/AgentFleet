import type {
  ModelLabLossPoint,
  ModelLabRunPosition,
  ModelLabTrainingJob,
  ModelLabTrainingSettings,
  ModelLabTrainingStage,
} from "@/wire/modelLab";
import type { Recipe, RecipeSetting } from "./recipe";
import { COMPRESSIONS, NAME_LIMIT, SETTINGS } from "./recipeSettings";

/*
  The rules of the run view that do not need the screen: where a job is, how long is left, what the loss says, which
  settings a fix changes, and the recipe for another run.
*/

/** The words for each stage: its name in the trail, and what happens meanwhile. */
const STAGES: Record<ModelLabTrainingStage, { name: string; about: string }> = {
  starting: { name: "Get ready", about: "The training engine is starting." },
  loading: { name: "Load the model", about: "It goes from the disk to the graphics card. The first time, it is downloaded, and that can take long." },
  training: { name: "Learn from your examples", about: "The model answers, sees how far off it was, and corrects its learned part." },
  saving: { name: "Save what it learned", about: "The learned part is written to the disk." },
  exporting: { name: "Make the finished file", about: "The file is put together and compressed. It can look as if nothing happens for some minutes. That is normal." },
  registering: { name: "Add it to your models", about: "Ollama on this computer gets the new model." },
  done: { name: "Done", about: "" },
};

const TRAINED_TRAIL: ModelLabTrainingStage[] = ["starting", "loading", "training", "saving", "exporting", "registering"];
/** The untouched copy learns nothing, so it has no learning and no saving. */
const COPY_TRAIL: ModelLabTrainingStage[] = ["starting", "loading", "exporting", "registering"];

export type TrailStep = { stage: ModelLabTrainingStage; name: string; state: "past" | "now" | "next" };

/** The stages of the part that is active, with where it is now. */
export function trailOf(job: Pick<ModelLabTrainingJob, "stage" | "run">): TrailStep[] {
  const stages = job.run?.kind === "baseline" && COPY_TRAIL.includes(job.stage) ? COPY_TRAIL : TRAINED_TRAIL;
  const now = stages.indexOf(job.stage);
  return stages.map((stage, index) => ({
    stage,
    name: STAGES[stage].name,
    state: now === -1 || index < now ? "past" : index === now ? "now" : "next",
  }));
}

/** The name of a stage in plain words. */
export function stageName(stage: ModelLabTrainingStage): string {
  return STAGES[stage].name;
}

/** What happens in a stage, in one or two sentences. */
export function stageAbout(stage: ModelLabTrainingStage): string {
  return STAGES[stage].about;
}

/** "Part 1 of 2: making the untouched copy". Null when the backend does not say which part it is; no count for a job of one part. */
export function partText(run: ModelLabRunPosition | null | undefined): string | null {
  if (!run) return null;
  const what = run.kind === "baseline" ? "making the untouched copy" : "teaching your model";
  return run.count > 1 ? `Part ${run.number} of ${run.count}: ${what}` : what.charAt(0).toUpperCase() + what.slice(1);
}

/** One reading of the progress: the step, and when it was seen (in milliseconds). */
export type PaceReading = { step: number; at: number };

/** The fewest steps and the shortest time that say something about the speed. */
const PACE_STEPS = 3;
const PACE_MS = 30_000;
/** Only the newest readings count, so that a slow start does not spoil the estimate. */
const PACE_KEPT = 60;

/** The readings with a new one added. A step that did not move adds nothing; a step that went back starts again. */
export function addReading(readings: PaceReading[], next: PaceReading): PaceReading[] {
  const last = readings.at(-1);
  if (last && last.step === next.step) return readings;
  if (last && next.step < last.step) return [next];
  return [...readings, next].slice(-PACE_KEPT);
}

/** The seconds of learning left at the speed seen so far, or null while that is not known well enough. */
export function secondsLeft(readings: PaceReading[], totalSteps: number): number | null {
  const first = readings[0];
  const last = readings.at(-1);
  if (!first || !last || totalSteps <= 0) return null;
  const steps = last.step - first.step;
  const time = last.at - first.at;
  if (steps < PACE_STEPS || time < PACE_MS) return null;
  return (Math.max(0, totalSteps - last.step) * time) / steps / 1000;
}

/** A rough time in words: no seconds, and coarser when it is long. */
export function aboutTime(seconds: number): string {
  const minutes = Math.round(seconds / 60);
  if (minutes < 1) return "less than a minute";
  if (minutes < 20) return `about ${minutes} min`;
  if (minutes < 55) return `about ${Math.round(minutes / 5) * 5} min`;
  const tens = Math.round(minutes / 10) * 10;
  const rest = tens % 60;
  return rest === 0 ? `about ${tens / 60} h` : `about ${Math.floor(tens / 60)} h ${rest} min`;
}

/** The loss points that can be drawn, in the order of their steps. */
export function lossPoints(history: ModelLabLossPoint[] | null | undefined): ModelLabLossPoint[] {
  return (history ?? []).filter((point) => Number.isFinite(point.step) && Number.isFinite(point.loss)).sort((a, b) => a.step - b.step);
}

export type LossTrend = "early" | "very-low" | "rising" | "falling" | "flat" | "unchanged";

/** Below this the model probably repeats its examples. */
const VERY_LOW = 0.2;

/** Where the loss is going. Single steps jump up and down, so the averages of fifths of the run are compared. */
export function lossTrend(points: ModelLabLossPoint[]): LossTrend {
  if (points.length < 10) return "early";
  const size = Math.max(2, Math.floor(points.length / 5));
  const average = (from: number, to?: number) => {
    const part = points.slice(from, to);
    return part.reduce((sum, point) => sum + point.loss, 0) / part.length;
  };
  const start = average(0, size);
  const before = average(-2 * size, -size);
  const end = average(-size);
  if (end < VERY_LOW) return "very-low";
  if (end > start * 1.05) return "rising";
  if (end < before * 0.95) return "falling";
  return end < start * 0.9 ? "flat" : "unchanged";
}

/** One sentence that says what the loss means, for a job that still runs or one that has ended. */
export function lossMeaning(trend: LossTrend, running: boolean): string {
  switch (trend) {
    case "early":
      return running ? "It is too early to say. A steep fall at the start is normal." : "There were too few steps to say much about it.";
    case "very-low":
      return "Very low: the model may repeat your examples word for word. Test it with a question that is not in them. If it repeats, go through the examples fewer times.";
    case "rising":
      return "Going up: this is not a good sign. If it stays this way, let each step go less far next time.";
    case "falling":
      return running
        ? "Falling: this is good. The model gets closer to your examples."
        : "Falling until the end: this is good, and it could have learned more. Going through the examples more often may help.";
    case "flat":
      return "It fell and is now flat: the model has learned what it can from these examples. More time will hardly change it.";
    case "unchanged":
      return "Hardly any change: the model answered much like your examples from the start, or it learns very little from them.";
  }
}

/** Round numbers for the vertical axis: 0, the middle and the top. */
export function lossTicks(points: ModelLabLossPoint[]): number[] {
  const highest = Math.max(0, ...points.map((point) => point.loss));
  if (highest === 0) return [0, 0.5, 1];
  const unit = 10 ** Math.floor(Math.log10(highest));
  const top = unit * ([1, 1.5, 2, 3, 4, 5, 6, 8, 10].find((step) => step * unit >= highest) ?? 10);
  return [0, top / 2, top];
}

/** A setting's value as a person reads it. */
export function settingValue(setting: RecipeSetting, settings: Partial<ModelLabTrainingSettings>): string {
  const value = settings[setting];
  if (value === undefined || value === null) return "not known";
  if (setting === "compression") return COMPRESSIONS.find((entry) => entry.id === value)?.name ?? String(value);
  if (typeof value === "boolean") return value ? "yes" : "no";
  if (setting === "maxSteps" && value === 0) return "off";
  if (setting === "maxSeqLength") return `${Number(value).toLocaleString("en-US")} tokens`;
  // A small learning rate would print as 5e-5.
  if (setting === "learningRate") return Number(value).toFixed(10).replace(/\.?0+$/, "");
  return typeof value === "number" ? value.toLocaleString("en-US") : String(value);
}

export type SettingChange = { setting: RecipeSetting; name: string; before: string | null; after: string };

const SETTING_ORDER = Object.keys(SETTINGS) as RecipeSetting[];

/** What a suggestion changes. `before` is null for an old job that did not keep its settings. */
export function settingChanges(settings: ModelLabTrainingSettings | null | undefined, changes: Partial<ModelLabTrainingSettings>): SettingChange[] {
  return SETTING_ORDER.filter((setting) => changes[setting] !== undefined && changes[setting] !== null).map((setting) => ({
    setting,
    name: SETTINGS[setting].name,
    before: settings ? settingValue(setting, settings) : null,
    after: settingValue(setting, changes),
  }));
}

/** The name with the next free number: "my-tone" gives "my-tone-2". Always a name the server accepts. */
export function freeName(name: string, taken: readonly string[]): string {
  const used = new Set(taken.map((entry) => entry.toLowerCase()));
  const clean = name.toLowerCase().replace(/[^a-z0-9._-]+/g, "-").replace(/^[^a-z0-9]+/, "") || "model";
  const numbered = /^(.+)-(\d{1,2})$/.exec(clean);
  const stem = numbered ? numbered[1] : clean;
  for (let number = numbered ? Number(numbered[2]) + 1 : 2; ; number++) {
    const ending = `-${number}`;
    const candidate = stem.slice(0, NAME_LIMIT - ending.length) + ending;
    if (!used.has(candidate)) return candidate;
  }
}

/**
 * The recipe for another run like this one, with the given changes. `listedBases` are the ids the lab offers: a base that is
 * not among them was typed in and keeps its stock model.
 */
export function reuseRecipe(
  job: ModelLabTrainingJob,
  listedBases: readonly string[],
  takenNames: readonly string[],
  changes: Partial<ModelLabTrainingSettings> = {},
): Partial<Recipe> {
  return {
    baseId: job.baseModel,
    stockModel: listedBases.includes(job.baseModel) ? null : job.stockModel,
    datasetId: job.datasetId,
    ...(job.settings ?? {}),
    ...changes,
    name: freeName(job.name, takenNames),
  };
}

/** What happened to a failed job, as a short heading. */
export function failureTitle(job: Pick<ModelLabTrainingJob, "suggestion">): string {
  switch (job.suggestion?.code) {
    case "out-of-memory":
      return "The graphics card ran out of memory";
    case "all-too-long":
      return "All your examples were too long";
    case "disk-full":
      return "The disk is full";
    default:
      return "Something went wrong";
  }
}

/** How far a job came before it ended early: "It ended in part 2 of 2, at “Learn from your examples”, step 12 of 120." */
export function endedWhere(job: Pick<ModelLabTrainingJob, "stage" | "step" | "totalSteps" | "run">): string {
  const part = job.run && job.run.count > 1 ? `in part ${job.run.number} of ${job.run.count}, ` : "";
  const step = job.stage === "training" && job.totalSteps > 0 ? `, step ${job.step} of ${job.totalSteps}` : "";
  return `It ended ${part}at “${stageName(job.stage)}”${step}.`;
}

/** Why examples were left out, or null when none were. */
export function leftOutText(job: Pick<ModelLabTrainingJob, "rowsDropped" | "settings">): string | null {
  const count = job.rowsDropped ?? 0;
  if (count <= 0) return null;
  const limit = job.settings ? ` (${settingValue("maxSeqLength", job.settings)})` : "";
  return count === 1
    ? `1 example was left out. It was longer than the longest allowed one${limit}, or it held no answer to learn from.`
    : `${count.toLocaleString("en-US")} examples were left out. They were longer than the longest allowed one${limit}, or they held no answer to learn from.`;
}
