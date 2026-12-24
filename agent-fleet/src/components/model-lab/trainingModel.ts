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

/** The versions a job reports as one line, such as "torch 2.4, peft 0.12", or null when none are reported. */
export function versionsText(versions: ModelLabTrainingJob["versions"]): string | null {
  if (!versions) return null;
  if (typeof versions === "string") return versions.trim() === "" ? null : versions;
  // A version the runner could not find is null: it is left out.
  const entries = Object.entries(versions).filter((entry): entry is [string, string] => typeof entry[1] === "string" && entry[1] !== "");
  return entries.length === 0 ? null : entries.map(([name, version]) => `${name} ${version}`).join(", ");
}
