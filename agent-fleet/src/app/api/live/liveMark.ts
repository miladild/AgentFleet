// The mark of one answer of the live view's route: a short hash of the answer, so a poll that finds nothing new can be
// answered with the mark alone. Server-only (it uses node:crypto); the browser side is in components/live/liveFeedPolicy.ts.

import { createHash } from "node:crypto";

/** Length of the mark in hex characters: 16 is 64 bits, far more than the answers that one plan's feed can produce. */
const MARK_LENGTH = 16;

/** A short hash of an answer's JSON text. The same answer always gives the same mark. */
export function markOf(answerJson: string): string {
  return createHash("sha1").update(answerJson).digest("hex").slice(0, MARK_LENGTH);
}

/**
 * True when the answer the page holds (its mark, sent back as `etag`) is still the answer to give: the same mark, no
 * new events, and no further page of the record waiting. Only then does the route send the mark alone.
 */
export function canAnswerUnchanged(input: { etag: string; mark: string; newEvents: number; more: boolean }): boolean {
  return input.etag !== "" && input.etag === input.mark && input.newEvents === 0 && !input.more;
}
