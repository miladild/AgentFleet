import type { ModelLabCompression } from "@/wire/modelLab";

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

/** One part of what the graphics card holds while the model learns. */
export type MemoryPart = { id: "model" | "learned" | "working" | "spare"; label: string; gb: number; setting: RecipeSetting | "base" | null };

export type Estimate = {
  parts: MemoryPart[];
  totalGb: number;
  cardGb: number | null;
  verdict: FitVerdict;
  minutes: number;
  diskGb: number;
  freeDiskGb: number | null;
  /** Examples longer than the longest allowed one; null until the lengths are known. */
  leftOut: number | null;
};

/** What every view gets. `change` replaces the given fields; `estimate` is null while a choice it needs is missing. */
export type RecipeViewProps = {
  recipe: Recipe;
  change: (patch: Partial<Recipe>) => void;
  estimate: Estimate | null;
};
