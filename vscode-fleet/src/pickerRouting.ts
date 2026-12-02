// Which durable context a model-picker request joins, and how its messages are identified. Kept free of the vscode module.
import { createHash } from "node:crypto";

/** Which durable context a model-picker request belongs to, and how the backend should record it. */
export interface PickerRouting {
  /** A hyphenated GUID when the request is journaled; a GUID without hyphens opts out. */
  threadId: string;
  contextId: string | null;
  /** Joined an existing chat: record the messages, leave that chat's visible transcript alone. */
  journalOnly: boolean;
  /** The id to hand back in the invisible data part (only with the experimental carrier). */
  carrierId: string | null;
}

/**
 * The model picker has no per-chat id of its own. A link set with "Continue a fleet chat" wins: every
 * Fleet Router request then joins that chat until the link is removed. Otherwise the experimental carrier
 * gives each chat its own context. Otherwise the request is not journaled at all, so title generation and
 * other side requests never create contexts.
 */
export function routePickerRequest(options: {
  carrierEnabled: boolean;
  carriedId: string | null;
  linkedId: string | null;
  newId: () => string;
}): PickerRouting {
  if (options.linkedId) {
    return { threadId: options.linkedId, contextId: options.linkedId, journalOnly: true, carrierId: null };
  }

  if (options.carrierEnabled) {
    const id = options.carriedId ?? options.newId();
    return { threadId: id, contextId: id, journalOnly: false, carrierId: id };
  }

  return { threadId: options.newId().replace(/-/g, ""), contextId: null, journalOnly: false, carrierId: null };
}

/**
 * The model picker's messages have no ids, and several picker chats may join the same conversation, so an
 * index would collide. The content decides instead: a message replayed on the next turn is recognised and
 * not recorded twice.
 */
export function pickerMessageId(role: string, content: string): string {
  return `vp-${createHash("sha256").update(`${role}\n${content}`).digest("hex").slice(0, 24)}`;
}
