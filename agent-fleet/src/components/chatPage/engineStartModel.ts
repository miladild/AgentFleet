import type { FleetStatus } from "@/wire/live";
import type { Notice } from "../shared/messages";

type Node = FleetStatus["nodes"][number];

/** The button that starts Junie Local, the one engine the fleet can start from its machines list. */
export const START_ENGINE_LABEL = "Start Junie Local";

/** Shown while the request runs: the backend waits for the gateway to answer, which can take up to about three minutes. */
export const STARTING_ENGINE_TEXT = "Starting Junie Local. This can take up to three minutes.";

/** The cause the health check gives a machine when nothing listens at its address (see Machines/NodeDiagnosis.cs). */
const NOTHING_LISTENS = "port_closed";

/** The longest answer the note shows, so a long one cannot fill the machine's row. */
const NOTE_LIMIT = 400;

/**
 * Whether to offer the start button on a machine: the backend says it can start the machine's engine, and the health check
 * found nothing listening at its address. The button is never offered for a machine that is up, nor for one that is down for
 * another reason (a firewall, a name that leads nowhere, a key that is refused), where starting the program would not help.
 */
export function offersEngineStart(node: Pick<Node, "canStartEngine" | "diagnosis">): boolean {
  return node.canStartEngine === true && node.diagnosis?.cause === NOTHING_LISTENS;
}

/** The backend path that starts the engine of one machine. The name is encoded, and nothing else is in the path or the request. */
export function engineStartPath(name: string): string {
  return `/api/machines/${encodeURIComponent(name)}/engine`;
}

function clip(text: string): string {
  const trimmed = text.trim();
  return trimmed.length <= NOTE_LIMIT ? trimmed : `${trimmed.slice(0, NOTE_LIMIT - 1).trimEnd()}…`;
}

/**
 * The note for the backend's answer to a start. A start that worked ({ started: true, message }) is shown as it is; anything
 * else shows the backend's own sentence ({ error }), or a plain one with the status when the answer has none.
 */
export function startAnswerNote(status: number, body: unknown): Notice {
  const fields = typeof body === "object" && body !== null ? (body as Record<string, unknown>) : {};
  const message = typeof fields.message === "string" ? clip(fields.message) : "";
  const error = typeof fields.error === "string" ? clip(fields.error) : "";
  if (status === 200 && fields.started === true) return { text: message || "Junie Local started.", error: false };
  return { text: error || message || `Could not start Junie Local (HTTP ${status}).`, error: true };
}

/**
 * Whether to show the note under a machine. While the machine is down and the button is offered, only a note that reports a
 * failure is shown; otherwise only one that reports a start. So a failure does not stay on screen once the machine answers, and
 * a note about an earlier start does not stay beside a button that is offered again.
 */
export function showsNote(note: Notice | null, offered: boolean): boolean {
  return note !== null && note.error === offered;
}
