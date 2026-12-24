import type { ModelLabCompression, ModelLabHardware, ModelLabModelSize, ModelLabRunPosition, ModelLabTrainingSettings, ModelLabTrainingStage } from "@/wire/modelLab";

/*
  The recipe: everything a person decides before a model is taught. The guided path, the memory map and the workbench are
  three views of this one object, so a change in one shows in the others.
*/

/** What the person wants the model to get better at. */
export type RecipeGoal = "tone" | "format" | "task" | "facts" | "try";

export type Recipe = {
  goal: RecipeGoal | null;
  /** The id of a listed base, or the typed id when `stockModel` is not null. */
  baseId: string;
  /** Set only for a typed base: the Ollama model with the same chat template. */
  stockModel: string | null;
  datasetId: string;
  name: string;
  epochs: number;
  maxSteps: number;
  learningRate: number;
  maxSeqLength: number;
  loraRank: number;
  batchSize: number;
  compression: ModelLabCompression;
  includeBaseline: boolean;
};

/** The settings the change panel can explain and edit. */
export type RecipeSetting = "epochs" | "maxSteps" | "learningRate" | "maxSeqLength" | "loraRank" | "batchSize" | "compression" | "includeBaseline";

/** The three views of the lab's making part. */
export type LabWay = "guided" | "map" | "workbench";

/** How sure it is that the job fits the card. */
export type FitVerdict = "fits" | "tight" | "too-big" | "unknown";

/** Where a part lives. */
export type MemoryPlace = "card" | "ram" | "ssd";

/** One part of what the computer holds while the model learns, or while a finished model answers. */
export type MemoryPart = {
  id: "model" | "learned" | "working" | "spare" | "parked" | "conversation" | "download" | "file";
  place: MemoryPlace;
  label: string;
  gb: number;
  /** What changes its size; null when nothing in the recipe does. */
  setting: RecipeSetting | "base" | null;
};

export type Estimate = {
  parts: MemoryPart[];
  /** What the parts on the card come to. */
  totalGb: number;
  cardGb: number | null;
  verdict: FitVerdict;
  minutes: number;
  diskGb: number;
  freeDiskGb: number | null;
  /** Examples longer than the longest allowed one; null until the lengths are known. */
  leftOut: number | null;
  /** Whether the untouched copy, which is not compressed while it is made, is larger than the card. */
  copyTooBig: boolean;
  /** Things to know before starting that the verdict does not say, such as an untouched copy that is larger than the card. */
  warnings: string[];
};

/** The stage and the run of the job that is going, and what it makes, for the views that show it. */
export type ActiveRun = {
  stage: ModelLabTrainingStage;
  run: ModelLabRunPosition | null;
  baseModel: string;
  /** Null for a job from before settings were kept. */
  settings: ModelLabTrainingSettings | null;
};

/**
 * What every view gets. `change` replaces the given fields. `estimate` is null while a choice it needs is missing, and also for a typed
 * base without figures: a view then says that it cannot tell, and shows everything else.
 */
export type RecipeViewProps = {
  recipe: Recipe;
  change: (patch: Partial<Recipe>) => void;
  estimate: Estimate | null;
};

/** What the memory map gets on top. */
export type MemoryMapProps = RecipeViewProps & {
  size: ModelLabModelSize | null;
  hardware: ModelLabHardware | null;
  active: ActiveRun | null;
};
