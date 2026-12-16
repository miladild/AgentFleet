import type {
  ModelLabRuntimeCheck,
  ModelLabRuntimeUpdate,
  ModelLabRuntimeUpdateStage,
  ModelLabTrainingRuntime,
} from "@/wire/modelLab";

const STAGE_TEXT: Record<ModelLabRuntimeUpdateStage, string> = {
  installing: "Building the new environment",
  testing: "Testing it on a small model",
  switching: "Switching to it",
  done: "Finished",
};

/** The words for an update's stage. */
export function updateStageText(stage: ModelLabRuntimeUpdateStage): string {
  return STAGE_TEXT[stage] ?? stage;
}

/** Whether an update is still going, so its record is read again. */
export function isUpdateRunning(update: Pick<ModelLabRuntimeUpdate, "status"> | null | undefined): boolean {
  return update?.status === "running";
}

/**
 * The training environment as one line: the versions in use, or why they cannot be shown. Undefined means the page has not
 * read the environment yet; null means WSL did not answer.
 */
export function environmentText(runtime: ModelLabTrainingRuntime | null | undefined): string {
  if (runtime === undefined) return "Checking the training environment...";
  if (runtime === null) return "WSL did not answer, so the training environment could not be read.";
  if (runtime.state === "missing") return "Not set up yet. Run the setup script first.";
  if (runtime.state === "broken") return "Broken: its Python cannot run. Run the setup script again.";
  if (runtime.state === "installing") return "Being updated.";
  const parts = [
    runtime.unslothVersion ? `unsloth ${runtime.unslothVersion}` : null,
    runtime.unslothZooVersion ? `unsloth_zoo ${runtime.unslothZooVersion}` : null,
  ].filter((part): part is string => part !== null);
  return parts.length > 0 ? `In use: ${parts.join(", ")}.` : "In use. Its versions are not recorded.";
}

/** The result of a check as one line: the newest releases, and whether they differ from what is installed. */
export function checkText(check: ModelLabRuntimeCheck): string {
  const newest = `Newest on PyPI: unsloth ${check.available.unsloth}, unsloth_zoo ${check.available.unslothZoo}.`;
  return check.updateAvailable ? newest : `${newest} This is already the one in use.`;
}

/** The label of the update button, naming the unsloth release it installs. */
export function updateLabel(check: ModelLabRuntimeCheck): string {
  return `Update to ${check.available.unsloth}`;
}

/**
 * Whether an update can be started now: a check found a newer release, no lab job or plan blocks it, and no update runs.
 */
export function canStartUpdate(check: ModelLabRuntimeCheck | null, busyReason: string | null, running: boolean): boolean {
  return check !== null && check.updateAvailable && busyReason === null && !running;
}

/** Whether a rollback can be asked now: an earlier environment is kept, and no lab job, plan or update blocks it. */
export function canRollBack(runtime: ModelLabTrainingRuntime | null | undefined, busyReason: string | null, running: boolean): boolean {
  return runtime?.state === "ready" && runtime.previousVersion !== null && busyReason === null && !running;
}

/** The headline of an update: what it is doing, or how it ended. */
export function updateHeadline(update: Pick<ModelLabRuntimeUpdate, "status" | "stage" | "unslothVersion">): string {
  switch (update.status) {
    case "running":
      return `${updateStageText(update.stage)}, for unsloth ${update.unslothVersion}.`;
    case "done":
      return `Now using unsloth ${update.unslothVersion}. The earlier environment is kept for a rollback.`;
    case "failed":
      return `The update to unsloth ${update.unslothVersion} failed. The environment in use was not changed.`;
    case "stopped":
      return "The update was stopped. The environment in use was not changed.";
    default:
      return "The update was interrupted by a restart. The environment in use was not changed.";
  }
}

/** The pill tone for an update's status. */
export function updateTone(status: ModelLabRuntimeUpdate["status"]): "green" | "red" | "amber" | "plain" {
  if (status === "done") return "green";
  if (status === "failed") return "red";
  if (status === "running") return "amber";
  return "plain";
}
