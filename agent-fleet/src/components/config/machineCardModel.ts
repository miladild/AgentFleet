import type { NodeStatus } from "@/wire/live";
import { engineLabel, keyAdvice, servesOwnModel } from "../shared/nodeApi.ts";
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

/** The reason the backend gives a machine that answered the request with a refusal to serve it without a key (HTTP 401 or 403). */
export const UNAUTHORIZED_REASON = "unauthorized";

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
  if (status.reason === UNAUTHORIZED_REASON) return "reachable, but it refused the request (a key is needed)";
  return status.listsModels ? "model listed, but it did not answer" : "reachable, but the model is not installed there";
}

/**
 * The warning under a machine whose last check was a warning or a failure. The engine matters for two of them: a machine that
 * refused the request needs a key (which one depends on the engine), and the model of Junie Local or Strata is not one to
 * download through Ollama, so a missing one is picked from what the machine lists instead.
 */
export function statusNoteText(status: NodeStatus, model: string, unreachableHint: string, api?: string | null): string {
  if (status.reachable && status.reason === UNAUTHORIZED_REASON) {
    return `Reachable, but it refused the request (HTTP 401 or 403). ${keyAdvice(api)}`;
  }
  if (status.reachable && status.listsModels) {
    return `The model is listed, but it did not answer a small test request${status.reason ? ` (${status.reason})` : ""}. Fleet will check again in a few minutes.`;
  }
  if (status.reachable) {
    return servesOwnModel(api)
      ? `Reachable, but ${engineLabel(api)} does not serve ${model}. Pick the model it lists: under Edit, Check and list models.`
      : `Reachable, but ${model} is not downloaded there yet. Download it, or pick an installed model under Edit.`;
  }
  return unreachableHint;
}

/** True when a machine's model can be downloaded onto it through Ollama to fix a missing model: not for Junie Local or Strata, which serve their own. */
export function canDownloadModel(status: NodeStatus, api?: string | null): boolean {
  return status.reachable && !status.listsModels && status.reason !== UNAUTHORIZED_REASON && !servesOwnModel(api);
}
