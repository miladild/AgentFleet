import * as vscode from "vscode";
import {
type WireMessage
} from "./fleetLink";
import { backendFetch, sessionsUrl } from "./backend";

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

// A conversation's durable context id. The backend keeps ONE record per context (messages, tool calls,
// pinned decisions, plans, handoffs) and the web UI, @fleet and plan runs all join it by this id, so a chat
// started here can be continued in the web UI and back. It must be a hyphenated GUID: anything else is
// not journaled, which is also how a request opts out.
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export const isContextId = (value: unknown): value is string => typeof value === "string" && GUID.test(value);

export const CONTEXT_MIME = "application/vnd.agent-fleet.context+json";

// @fleet: the id travels in the metadata of each response, which VS Code hands back in the history of
// the next request of the same chat. Only our own participant's turns are trusted. "continued" marks a
// chat started with "Continue a fleet chat", whose history is the fleet's saved transcript.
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

// Model picker: the id travels in an invisible data part of the model's reply (opt-in, see the
// agentFleet.contextCarrier setting), which VS Code should return inside the assistant message of the
// next request. Nothing is inferred from the text of the conversation.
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

// Message ids must not change between turns, or the journal would record every replayed message again.
export function stableMessageIds(contextId: string, messages: WireMessage[]): void {
  messages.forEach((message, index) => {
    message.id = `${contextId.slice(0, 8)}-m${index}`;
  });
}

// Mirrors the conversation into the backend's session list (the same record the runs write into), so it
// shows up in, and can be resumed from, the web UI's "Sessions" panel. A null title keeps the saved one.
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

export interface SessionSummary {
  id: string;
  title: string;
  updatedAtUtc: string;
  messageCount: number;
}

// The saved transcript of a fleet conversation, or null when it cannot be read (deleted, or no backend).
export async function loadTranscript(contextId: string): Promise<unknown | null> {
  try {
    const res = await backendFetch(`${sessionsUrl()}/${contextId}`);
    if (!res.ok) return null;
    return ((await res.json()) as { messages?: unknown }).messages ?? null;
  } catch {
    return null;
  }
}
