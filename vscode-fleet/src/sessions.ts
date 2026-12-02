import * as vscode from "vscode";
import {
type WireMessage
} from "./fleetLink";
import { backendFetch, backendJson, sessionsUrl } from "./backend";
import { isHyphenatedGuid } from "./approvalPrompts";

/** The title of a saved session: the first user message with its whitespace collapsed, cut to 42 characters, or "Untitled" when it has no text. */
export function deriveTitle(messages: readonly WireMessage[]): string {
  const firstUser = messages.find((m) => m.role === "user" && typeof m.content === "string");
  if (!firstUser) {
    return "Untitled";
  }

  const text = String(firstUser.content).trim().replace(/\s+/g, " ");
  if (!text) {
    return "Untitled";
  }

  return text.length > 42 ? `${text.slice(0, 42).trimEnd()}\u2026` : text;
}

/**
 * Whether a value is a conversation's durable context id. The backend keeps one record per context and the web UI,
 * @fleet and plan runs all join it by this id, so only a hyphenated GUID is accepted; anything else is not journaled,
 * which is also how a request opts out.
 */
export const isContextId = (value: unknown): value is string => typeof value === "string" && isHyphenatedGuid(value);

/** The MIME type of the data part that carries a conversation's context id inside a model reply. */
export const CONTEXT_MIME = "application/vnd.agent-fleet.context+json";

/**
 * Finds the context id of an @fleet chat from the metadata of the last response this participant gave, which VS Code
 * returns in the history of the next request. Only our own turns are trusted. `continued` is true for a chat started
 * with "Continue a fleet chat", whose history is the fleet's saved transcript. Returns null when there is no such turn.
 */
export function fleetChatFromHistory(
  history: readonly (vscode.ChatRequestTurn | vscode.ChatResponseTurn)[],
): { contextId: string; continued: boolean } | null {
  for (let i = history.length - 1; i >= 0; i--) {
    const turn = history[i];
    if (turn instanceof vscode.ChatResponseTurn && turn.participant === "agent-fleet.fleet") {
      const metadata = turn.result?.metadata as { fleetContextId?: unknown; fleetContinued?: unknown } | undefined;
      const id = metadata?.fleetContextId;
      if (isContextId(id)) return { contextId: id, continued: metadata?.fleetContinued === true };
    }
  }
  return null;
}

/**
 * Finds the context id a model-picker chat carries in an invisible data part of the model's reply, or null. The
 * carrier is opt-in through the agentFleet.contextCarrier setting. Nothing is inferred from the text of the conversation.
 */
export function contextIdFromRequestMessages(messages: readonly vscode.LanguageModelChatRequestMessage[]): string | null {
  for (let i = messages.length - 1; i >= 0; i--) {
    for (const part of messages[i].content) {
      if (part instanceof vscode.LanguageModelDataPart && part.mimeType === CONTEXT_MIME) {
        try {
          const id = (JSON.parse(new TextDecoder().decode(part.data)) as { fleetContextId?: unknown }).fleetContextId;
          if (isContextId(id)) return id;
        } catch {
          // Not ours, or damaged: ignore it.
        }
      }
    }
  }
  return null;
}

/**
 * Gives each message an id made from the context id and its position. The ids must not change between turns, or the
 * journal would record every replayed message again.
 */
export function stableMessageIds(contextId: string, messages: WireMessage[]): void {
  messages.forEach((message, index) => {
    message.id = `${contextId.slice(0, 8)}-m${index}`;
  });
}

/**
 * Mirrors the conversation into the backend's session list, the same record the runs write, so the web UI's "Sessions"
 * panel shows it and can resume it. A null title keeps the saved one. A failed save is ignored so it cannot fail the turn.
 */
export async function saveSession(contextId: string, messages: readonly WireMessage[], title: string | null): Promise<void> {
  try {
    await backendFetch(`${sessionsUrl()}/${contextId}`, {
      method: "PUT",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({ title, messages }),
    });
  } catch {
    // Best-effort: a failed session save shouldn't fail the chat turn itself.
  }
}

/** One row of the backend's session list: the id, the title, the last update time in UTC and the number of messages. */
export interface SessionSummary {
  id: string;
  title: string;
  updatedAtUtc: string;
  messageCount: number;
}

/** The saved transcript of a fleet conversation, or null when it cannot be read (deleted, or no backend). */
export async function loadTranscript(contextId: string): Promise<unknown | null> {
  try {
    const res = await backendJson(`${sessionsUrl()}/${contextId}`);
    if (!res.ok) return null;
    return ((res.data as { messages?: unknown }).messages) ?? null;
  } catch {
    return null;
  }
}
