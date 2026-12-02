import type { FitLatestResult, FitSizeResult } from "./fitPresentation";

/** The context lengths, in tokens, that a fit measurement tries in order from smallest to largest. */
export const CONTEXTS = [12288, 16384, 24576, 32768];

/** A machine as the fit view needs it: its name, the model it runs, whether it is a vision machine, and its API and context settings. */
export type FitNode = {
  name: string;
  model: string;
  vision: boolean;
  api?: string | null;
  contextLength?: number | null;
};

/** A fit measurement job as the backend reports it, with the sizes measured so far and its state. */
export type FitJob = {
  id: string;
  node: string;
  model: string;
  state: string;
  currentContext: number | null;
  results: FitSizeResult[];
  recommendation: FitLatestResult["recommendation"];
  startedAtUtc: string;
  finishedAtUtc: string | null;
  reason: string | null;
};

type FitJobProgress = {
  progress: number;
  position: number;
  remaining: string;
};

/**
 * Why context fit cannot run on a machine, or null when it can.
 * Vision machines and machines on the OpenAI API are not measured.
 */
export function fitUnavailableReason(node: Pick<FitNode, "vision" | "api">): string | null {
  if (node.vision) return "Context fit is not available for a vision machine.";
  if (node.api?.toLowerCase() === "openai") return "Context fit is not available for this machine's API.";
  return null;
}

/** True when the latest measurement was made for a model other than the one now selected. */
export function fitModelChanged(latest: FitLatestResult | null, model: string): boolean {
  return latest !== null && latest.model !== model;
}

/** Minutes left for a running job, extrapolated from the average time per size so far. */
export function fitRemainingMinutes(job: FitJob | null, now: number): string {
  const completed = job?.results.length ?? 0;
  if (!job || completed === 0 || job.state !== "running") return "unknown";
  const msPerSize = (now - new Date(job.startedAtUtc).getTime()) / completed;
  const minutes = Math.ceil((msPerSize * (CONTEXTS.length - completed)) / 60000);
  return `${Math.max(1, minutes)}`;
}

/** How far a fit job has got: the sizes done, the position of the size being measured, and the minutes left as text. */
export function fitJobProgress(job: FitJob | null, now: number): FitJobProgress {
  const completed = job?.results.length ?? 0;
  return {
    progress: Math.max(0, Math.min(CONTEXTS.length, completed)),
    position: job?.currentContext
      ? CONTEXTS.indexOf(job.currentContext) + 1
      : Math.min(CONTEXTS.length, Math.max(1, completed)),
    remaining: fitRemainingMinutes(job, now),
  };
}
