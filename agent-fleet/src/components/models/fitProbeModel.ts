import type { FitLatestResult, FitSizeResult } from "./fitPresentation";

export const CONTEXTS = [12288, 16384, 24576, 32768];

export type FitNode = {
  name: string;
  model: string;
  vision: boolean;
  api?: string | null;
  contextLength?: number | null;
};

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

export type FitJobProgress = {
  progress: number;
  position: number;
  remaining: string;
};

export function fitUnavailableReason(node: Pick<FitNode, "vision" | "api">): string | null {
  if (node.vision) return "Context fit is not available for a vision machine.";
  if (node.api?.toLowerCase() === "openai") return "Context fit is not available for this machine's API.";
  return null;
}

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
