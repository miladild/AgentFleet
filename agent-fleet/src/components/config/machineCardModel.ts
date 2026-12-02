import type { NodeStatus } from "./configTypes";
import type { StatusTone } from "../shared/visionPresentation";

/** The context sizes offered in a machine's settings, in tokens. */
export const CONTEXT_SIZES = [8192, 12288, 16384, 24576, 32768, 65536, 131072];

const DOT_CLASSES: Record<StatusTone, string> = {
  ready: "bg-emerald-400",
  warn: "bg-amber-400",
  down: "bg-red-500",
  off: "bg-neutral-500",
  unknown: "bg-neutral-600",
};

/** The Tailwind colour class for a machine's status dot, one per status tone. */
export function machineDotClass(tone: StatusTone): string {
  return DOT_CLASSES[tone];
}

/** The tooltip on a machine's status dot: what the last check found. */
export function machineDotTitle(status: NodeStatus | undefined, tone: StatusTone): string {
  if (!status) return "not checked yet (new or just saved)";
  if (tone === "off") return "turned off by its Vision machine setting";
  if (status.ready) return "ready to answer";
  if (!status.reachable) return "not reachable";
  return status.listsModels ? "model listed, but it did not answer" : "reachable, but the model is not installed there";
}

/** The warning under a machine whose last check was a warning or a failure. */
export function statusNoteText(status: NodeStatus, model: string, unreachableHint: string): string {
  if (status.reachable && status.listsModels) {
    return `The model is listed, but it did not answer a small test request${status.reason ? ` (${status.reason})` : ""}. Fleet will check again in a few minutes.`;
  }
  if (status.reachable) {
    return `Reachable, but ${model} is not downloaded there yet. Download it, or pick an installed model under Edit.`;
  }
  return unreachableHint;
}
