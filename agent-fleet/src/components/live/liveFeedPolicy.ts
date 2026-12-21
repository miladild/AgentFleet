// How the live view's polls react to what they get back: how long to wait before the next read, when to give up, and
// which answers keep the current view. Kept apart from the hooks so it can be tested without React.

import type { LiveCurrent } from "@/wire/plan";
import type { PlanRunEvent } from "@/wire/runEvents";
import type { LiveEvent } from "@/wire/live";

/** Reads every two seconds while a plan or planning turn moves by itself. */
export const FAST_MS = 2000;
/** While a plan waits for a person (approval, a blocked step): it only changes on their action, which wakes the poll. */
export const WAITING_MS = 8000;
/** Once a plan cannot change any more. */
export const SLOW_MS = 15000;
/** The longest wait while a finished plan keeps answering with nothing new. */
export const FINAL_MAX_MS = 60000;
/** A short pause between pages while a long record is caught up. */
export const CATCH_UP_MS = 200;
/** The longest wait between retries while the server does not answer. */
export const MAX_RETRY_MS = 30000;

/** Sent on window after a plan action went through, so the plan's feed reads again at once. */
export const PLAN_ACTED_EVENT = "live-plan-acted";

/** The text shown when the plan the page follows is gone. */
export const PLAN_GONE = "This plan no longer exists.";

/**
 * How long to wait before reading a plan again, by its status; at once (nearly) while the record has more pages. A done
 * or rejected plan keeps its status, so after `quietReads` answers in a row with nothing new the wait grows, up to a
 * minute. It does not stop: late entries and the machines' state still arrive.
 */
export function planPollDelay(status: string, more: boolean, quietReads = 0): number {
  if (more) return CATCH_UP_MS;
  if (status === "running" || status === "approved") return FAST_MS;
  if (status === "awaiting-approval" || status === "blocked") return WAITING_MS;
  if (status !== "done" && status !== "rejected") return SLOW_MS;
  return Math.min(FINAL_MAX_MS, SLOW_MS * 2 ** Math.max(0, quietReads - 1));
}

/** The wait before the next try after `failures` failed reads in a row: two seconds, doubling, at most thirty. */
export function retryDelay(failures: number): number {
  return Math.min(MAX_RETRY_MS, FAST_MS * 2 ** Math.max(0, failures - 1));
}

/**
 * What a failed read means. A 404 is final (the plan or conversation is gone, or the id was never one): the page clears
 * what it shows and stops asking. Anything else (no answer, a 5xx) is passing: the page keeps what it shows and retries.
 */
export function readFailure(status: number, body: unknown, fallback: string): { gone: boolean; error: string } {
  const error = typeof body === "object" && body !== null ? (body as { error?: unknown }).error : undefined;
  const text = typeof error === "string" && error.trim() !== "" ? error : fallback;
  return { gone: status === 404, error: text };
}

/**
 * How far the server's clock is ahead of the browser's, in ms, from the serverTime of an answer and the browser time
 * it arrived at; the held value when the answer carries no readable time. Timers drawn against server timestamps add
 * it to Date.now(), so a browser whose clock is off does not shift them.
 *
 * A reading within OFFSET_JITTER_MS of the held one is only the network's delay varying, so the held value is kept:
 * the timers read whole seconds, and an offset that moved a few ms on every answer would redraw the whole view each time.
 */
export function serverOffset(serverTime: unknown, browserNow: number, held: number): number {
  const at = typeof serverTime === "string" ? Date.parse(serverTime) : Number.NaN;
  if (!Number.isFinite(at)) return held;
  const offset = at - browserNow;
  return Math.abs(offset - held) < OFFSET_JITTER_MS ? held : offset;
}

/** How far a new clock offset must differ from the held one before it replaces it. */
export const OFFSET_JITTER_MS = 250;

/** True when two answers of the current-target route name the same thing to show. */
export function sameTarget(a: LiveCurrent, b: LiveCurrent): boolean {
  if (a.kind === "plan" && b.kind === "plan") return a.planId === b.planId;
  if (a.kind === "planning" && b.kind === "planning") return a.contextId === b.contextId;
  return a.kind === b.kind;
}

/**
 * The follow page's next target. A failed answer (the backend did not answer) keeps what is shown, so a short outage
 * does not swap the run for the plan list or restart its feed; only a different target replaces the view.
 */
export function followNext(previous: LiveCurrent | null, ok: boolean, next: LiveCurrent | null): LiveCurrent | null {
  if (!ok || !next) return previous;
  return previous && sameTarget(previous, next) ? previous : next;
}

/** A short mark of a run log that changes whenever an entry is added or the oldest are trimmed off. */
export function runLogMark(events: PlanRunEvent[] | null | undefined): string {
  const list = events ?? [];
  const first = list[0];
  const last = list[list.length - 1];
  return `${list.length}|${first?.atUtc ?? ""}|${last?.atUtc ?? ""}|${last?.kind ?? ""}`;
}

/**
 * The plan to hold after a read. When the server left the run log out because it had not changed since `seen`, the
 * run log already held is kept (the same array, so what is drawn from it is not worked out again).
 */
export function withHeldRunLog<P extends { events?: PlanRunEvent[] | null }>(previous: P | null, next: P, unchanged: boolean): P {
  if (!unchanged || !previous) return next;
  return { ...next, events: previous.events };
}

/**
 * The cursor of the planning feed after a read. A new turn starts a new picture: its events are read again from its
 * start, so none fetched under the old turn (or skipped between the two reads of a tick) are lost. Returns the events
 * to keep from this read, whether the held ones must be dropped, and whether to read again at once.
 */
export function planningCursor(
  state: { after: number; turnStart: number },
  turnStartId: number | null,
  fresh: LiveEvent[],
  nextAfter = 0,
): { after: number; turnStart: number; reset: boolean; reread: boolean; keep: LiveEvent[] } {
  // The server's cursor counts the events it read but left out of the feed too, so a page of those does not repeat.
  const advance = (from: number) => Math.max(from, nextAfter, ...fresh.map((event) => event.id));
  if (turnStartId !== null && turnStartId !== state.turnStart) {
    // The cursor had passed the new turn's start: this read may have skipped its first events, so read them all again.
    if (state.after >= turnStartId) return { after: turnStartId - 1, turnStart: turnStartId, reset: true, reread: true, keep: [] };
    return { after: advance(turnStartId - 1), turnStart: turnStartId, reset: true, reread: false, keep: fresh };
  }
  return { after: advance(state.after), turnStart: state.turnStart, reset: false, reread: false, keep: fresh };
}

/**
 * The mark a full answer carries, to send back as `etag` on the next read. An answer without one (the demo's) gives
 * "", so nothing is sent and every read of it is a full one.
 */
export function markFrom(data: unknown): string {
  const mark = typeof data === "object" && data !== null ? (data as { mark?: unknown }).mark : undefined;
  return typeof mark === "string" ? mark : "";
}

/**
 * True when an answer is the mark-only answer to the mark that was sent: the page keeps the state it holds. Nothing is
 * taken as unchanged without a sent mark, so a page that dropped its state (or never had one) always gets a full answer.
 */
export function isUnchangedAnswer(data: unknown, sentMark: string): boolean {
  if (typeof data !== "object" || data === null) return false;
  const body = data as { unchanged?: unknown; mark?: unknown };
  return sentMark !== "" && body.unchanged === true && body.mark === sentMark;
}
