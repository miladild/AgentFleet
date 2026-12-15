import type {
  ModelLabDataset,
  ModelLabTrainingBase,
  ModelLabTrainingJob,
  ModelLabTrainingRequest,
  ModelLabTrainingStage,
  ModelLabTrainingStatus,
} from "@/wire/modelLab";

/*
  The training tab's rules that do not need the screen: the form's defaults and limits, what each typed value means,
  the request body, and the words for a job's stage and status. The server checks the ranges again; this only keeps the
  form honest while the user types.
*/

/** The ranges the server accepts. */
export const LIMITS = {
  epochs: { min: 1, max: 10 },
  maxSteps: { min: 0, max: 100000 },
  maxSeqLength: { min: 256, max: 8192 },
  learningRate: { min: 0, max: 1 },
} as const;

/** The longest job name, and the shape it must have: it becomes part of the model names on the machine. */
export const JOB_NAME_LIMIT = 60;
const JOB_NAME = /^[A-Za-z0-9][A-Za-z0-9 ._-]{0,59}$/;

/** The text of the form's fields. Numbers stay text until they are checked. */
export type TrainingForm = {
  /** True when the base model is typed in rather than picked from the list. */
  useCustomBase: boolean;
  baseId: string;
  customBase: string;
  customStock: string;
  datasetId: string;
  name: string;
  epochs: string;
  maxSteps: string;
  learningRate: string;
  maxSeqLength: string;
  includeBaseline: boolean;
};

/** The fields a problem can belong to. */
export type TrainingField = "base" | "customStock" | "dataset" | "name" | "epochs" | "maxSteps" | "learningRate" | "maxSeqLength";

/** The starting values of the form. The advanced ones are the server's own defaults. */
export function defaultForm(bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): TrainingForm {
  return {
    useCustomBase: false,
    baseId: bases[0]?.id ?? "",
    customBase: "",
    customStock: "",
    datasetId: datasets[0]?.id ?? "",
    name: "",
    epochs: "3",
    maxSteps: "0",
    learningRate: "0.0002",
    maxSeqLength: "2048",
    includeBaseline: true,
  };
}

/** A whole number in the range, or null when the text is not one. */
export function parseWhole(text: string, min: number, max: number): number | null {
  const trimmed = text.trim();
  if (!/^\d+$/.test(trimmed)) return null;
  const value = Number(trimmed);
  return value >= min && value <= max ? value : null;
}

/** A decimal above the minimum and at most the maximum, or null. Plain digits with an optional fraction only. */
export function parseDecimal(text: string, min: number, max: number): number | null {
  const trimmed = text.trim();
  if (!/^(\d+\.?\d*|\.\d+)$/.test(trimmed)) return null;
  const value = Number(trimmed);
  return value > min && value <= max ? value : null;
}

/** The message for each field that cannot be sent yet. An empty object means the form can be sent. */
export function trainingProblems(form: TrainingForm, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): Partial<Record<TrainingField, string>> {
  const problems: Partial<Record<TrainingField, string>> = {};
  if (form.useCustomBase) {
    if (form.customBase.trim() === "") problems.base = "Type the id of the base model.";
    if (form.customStock.trim() === "") problems.customStock = "Type the stock model this base comes from.";
  } else if (!bases.some((base) => base.id === form.baseId)) {
    problems.base = "Pick a base model.";
  }
  if (!datasets.some((dataset) => dataset.id === form.datasetId)) problems.dataset = "Pick a dataset.";
  if (!JOB_NAME.test(form.name.trim())) {
    problems.name = `Use 1 to ${JOB_NAME_LIMIT} characters: letters, digits, spaces, dots, hyphens or underscores, starting with a letter or digit.`;
  }
  if (parseWhole(form.epochs, LIMITS.epochs.min, LIMITS.epochs.max) === null) problems.epochs = `Use a whole number from ${LIMITS.epochs.min} to ${LIMITS.epochs.max}.`;
  if (parseWhole(form.maxSteps, LIMITS.maxSteps.min, LIMITS.maxSteps.max) === null) {
    problems.maxSteps = `Use a whole number from ${LIMITS.maxSteps.min} to ${LIMITS.maxSteps.max.toLocaleString("en-US")}.`;
  }
  if (parseDecimal(form.learningRate, LIMITS.learningRate.min, LIMITS.learningRate.max) === null) {
    problems.learningRate = "Use a number above 0 and at most 1, such as 0.0002.";
  }
  if (parseWhole(form.maxSeqLength, LIMITS.maxSeqLength.min, LIMITS.maxSeqLength.max) === null) {
    problems.maxSeqLength = `Use a whole number from ${LIMITS.maxSeqLength.min} to ${LIMITS.maxSeqLength.max}.`;
  }
  return problems;
}

/** The request body for the form, or null while a field has a problem. */
export function buildTrainingRequest(form: TrainingForm, bases: ModelLabTrainingBase[], datasets: ModelLabDataset[]): ModelLabTrainingRequest | null {
  if (Object.keys(trainingProblems(form, bases, datasets)).length > 0) return null;
  const picked = bases.find((base) => base.id === form.baseId);
  const baseModel = form.useCustomBase ? form.customBase.trim() : picked?.id ?? "";
  const stockModel = form.useCustomBase ? form.customStock.trim() : picked?.stockModel ?? "";
  return {
    baseModel,
    stockModel,
    datasetId: form.datasetId,
    name: form.name.trim(),
    epochs: parseWhole(form.epochs, LIMITS.epochs.min, LIMITS.epochs.max) ?? 0,
    maxSteps: parseWhole(form.maxSteps, LIMITS.maxSteps.min, LIMITS.maxSteps.max) ?? 0,
    learningRate: parseDecimal(form.learningRate, LIMITS.learningRate.min, LIMITS.learningRate.max) ?? 0,
    maxSeqLength: parseWhole(form.maxSeqLength, LIMITS.maxSeqLength.min, LIMITS.maxSeqLength.max) ?? 0,
    includeBaseline: form.includeBaseline,
  };
}

const STAGE_TEXT: Record<ModelLabTrainingStage, string> = {
  starting: "Starting",
  loading: "Loading the base model",
  training: "Training",
  saving: "Saving the weights",
  exporting: "Exporting to the machine",
  registering: "Adding to the model list",
  done: "Done",
};

/** The words for a job's stage. */
export function stageText(stage: ModelLabTrainingStage): string {
  return STAGE_TEXT[stage];
}

const STATUS_TEXT: Record<ModelLabTrainingStatus, string> = {
  running: "running",
  done: "finished",
  failed: "failed",
  stopped: "stopped",
  interrupted: "interrupted",
};

/** The words for a job's status. */
export function statusText(status: ModelLabTrainingStatus): string {
  return STATUS_TEXT[status];
}

/** The pill tone for a job's status. */
export function statusTone(status: ModelLabTrainingStatus): "green" | "red" | "amber" | "plain" {
  if (status === "done") return "green";
  if (status === "failed") return "red";
  if (status === "running") return "amber";
  return "plain";
}

/** Whether a job is still going, so the list is read again. */
export function isJobRunning(job: Pick<ModelLabTrainingJob, "status">): boolean {
  return job.status === "running";
}

/** The fraction of the steps done, from 0 to 1, or null when the total is not known yet. */
export function progressFraction(job: Pick<ModelLabTrainingJob, "step" | "totalSteps">): number | null {
  if (job.totalSteps <= 0) return null;
  return Math.min(1, Math.max(0, job.step / job.totalSteps));
}

/** "Step 40 of 200", or "Step 40" while the total is not known. */
export function stepText(job: Pick<ModelLabTrainingJob, "step" | "totalSteps">): string {
  return job.totalSteps > 0 ? `Step ${job.step} of ${job.totalSteps}` : `Step ${job.step}`;
}

/** The loss as the page shows it, or a plain note while none has been reported. */
export function lossText(loss: number | null): string {
  return loss === null ? "Loss not reported yet" : `Loss ${loss.toFixed(3)}`;
}

/**
 * The two models to compare a finished job with: its untrained base and its trained model. Null when the job is not
 * done or does not hold both.
 */
export function comparePreset(job: Pick<ModelLabTrainingJob, "status" | "models">): { baseline: string; candidate: string } | null {
  if (job.status !== "done") return null;
  const baseline = job.models.find((model) => model.kind === "baseline");
  const trained = job.models.find((model) => model.kind === "trained");
  return baseline && trained ? { baseline: baseline.name, candidate: trained.name } : null;
}

/** The words for a model a job made. */
export function modelKindText(kind: "baseline" | "trained"): string {
  return kind === "baseline" ? "Untrained base" : "Trained";
}

/** The versions a job reports as one line, such as "torch 2.4, peft 0.12", or null when none are reported. */
export function versionsText(versions: ModelLabTrainingJob["versions"]): string | null {
  if (!versions) return null;
  if (typeof versions === "string") return versions.trim() === "" ? null : versions;
  // A version the runner could not find is null: it is left out.
  const entries = Object.entries(versions).filter((entry): entry is [string, string] => typeof entry[1] === "string" && entry[1] !== "");
  return entries.length === 0 ? null : entries.map(([name, version]) => `${name} ${version}`).join(", ");
}
