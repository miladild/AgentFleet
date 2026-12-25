import type { ModelLabTrainingJob, ModelLabTrainingStatus } from "@/wire/modelLab";

/* The words for a training job, and what can be done with a finished one. */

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

/** Whether an ended job is only adding its kept model to Ollama: it ended before, and it learns nothing now. */
export function isAddingKept(job: Pick<ModelLabTrainingJob, "status" | "finishedUtc">): boolean {
  return job.status === "running" && job.finishedUtc !== null;
}

/** What to say about finished models that are not in Ollama yet, or null when there are none. A failed run has a reason of its own. */
export function notAddedNote(job: Pick<ModelLabTrainingJob, "status" | "notAdded" | "error">): { title: string; text: string } | null {
  const names = job.notAdded ?? [];
  if (names.length === 0 || job.status === "running") return null;
  const one = names.length === 1;
  const kept = `The ${one ? "file" : "files"} of ${names.join(" and ")} ${one ? "is" : "are"} kept on this computer.`;
  return {
    title: `The ${one ? "model is" : "models are"} finished, but not in Ollama yet`,
    text: job.status === "done" && job.error ? `${kept} Ollama did not take ${one ? "it" : "them"}: ${job.error}` : kept,
  };
}

/** The versions a job reports as one line, such as "torch 2.4, peft 0.12", or null when none are reported. */
export function versionsText(versions: ModelLabTrainingJob["versions"]): string | null {
  if (!versions) return null;
  if (typeof versions === "string") return versions.trim() === "" ? null : versions;
  // A version the runner could not find is null: it is left out.
  const entries = Object.entries(versions).filter((entry): entry is [string, string] => typeof entry[1] === "string" && entry[1] !== "");
  return entries.length === 0 ? null : entries.map(([name, version]) => `${name} ${version}`).join(", ");
}
