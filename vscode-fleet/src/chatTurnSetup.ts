import * as vscode from "vscode";
import { randomUUID } from "node:crypto";
import { takePendingContinuation } from "./chatContinuation";
import { buildHistory, readWholeChat, responseText } from "./chatContext";
import { INSTRUCTIONS_PREFIX, type WireMessage, asksToRunPlan, continuedMessages, otherChatTurns } from "./fleetLink";
import { duplicateFleetMcpToolNames, loadFleetMcpTools } from "./mcpTools";
import { deriveTitle, fleetChatFromHistory, loadTranscript, saveSession, stableMessageIds } from "./sessions";
import { randomId, shortId, toolOutputFence } from "./text";

// The steps of a @fleet turn before its tool rounds start, and the save after them. Each one is a function of its own, so
// the handler in chatParticipant.ts reads as the sequence it runs.

type HistoryTurn = vscode.ChatRequestTurn | vscode.ChatResponseTurn;

/**
 * The chat's durable context: the one this chat already has, the one picked with "Continue a fleet chat" for the next
 * new chat (taken once), or a new one. The handler hands it back as result metadata so the next turn finds it in history.
 */
export function chatIdentity(history: readonly HistoryTurn[]): { contextId: string; continued: boolean } {
  const known = fleetChatFromHistory(history);
  const pending = known ? undefined : takePendingContinuation();
  if (known) {
    return { contextId: known.contextId, continued: known.continued };
  }
  if (pending) {
    return { contextId: pending.id, continued: true };
  }
  return { contextId: randomUUID(), continued: false };
}

/**
 * The turns of this chat that @fleet was not part of, such as a plan worked out with GitHub Copilot, or null when there
 * are none. Read before anything is written to this response, so the copied chat ends with this request.
 */
export async function readOtherTurns(prompt: string, history: readonly HistoryTurn[]): Promise<string | null> {
  const fleetTurns = history.map((turn) => (turn instanceof vscode.ChatRequestTurn ? turn.prompt : responseText(turn)));
  const wholeChat = await readWholeChat();
  return wholeChat ? otherChatTurns(wholeChat, prompt, fleetTurns) : null;
}

/**
 * Works out whether this turn hands over a plan from the rest of the chat (handover) and whether plan mode is on.
 * "/plan" turns plan mode on for this chat only (the web UI's switch stays as it is), and it stays on for the rest of the
 * chat, so "change step 2" or "how is it going?" after the plan are still about the plan. Asking @fleet to run a plan
 * from earlier in the chat ("run the plan above") is the same as "/plan".
 */
export function planModeFor(
  command: string | undefined,
  prompt: string,
  history: readonly HistoryTurn[],
  otherTurns: string | null,
): { handover: boolean; planMode: boolean } {
  const handover = otherTurns !== null && (command === "plan" || asksToRunPlan(prompt));
  const planMode =
    command === "plan" ||
    handover ||
    history.some(
      (turn) =>
        (turn instanceof vscode.ChatRequestTurn && turn.command === "plan") ||
        (turn instanceof vscode.ChatResponseTurn && (turn.result?.metadata as { fleetPlanMode?: unknown } | undefined)?.fleetPlanMode === true),
    );
  return { handover, planMode };
}

/** Whether the turn is "/plan" with no request and no earlier plan in the chat, so there is nothing to plan yet. */
export function isBarePlanRequest(command: string | undefined, prompt: string, otherTurns: string | null): boolean {
  return command === "plan" && !prompt.trim() && !otherTurns;
}

/** Writes the progress line at the start of a turn that reads the chat or plans. */
export function announcePlanning(stream: vscode.ChatResponseStream, command: string | undefined, handover: boolean, otherTurns: string | null): void {
  if (otherTurns) {
    stream.progress(
      handover
        ? "Handing the plan from this chat to the fleet: the strongest machine checks it against the code and turns it into steps for your machines. Nothing is changed until you approve."
        : "Read the rest of this chat too (the turns @fleet was not part of).",
    );
  } else if (command === "plan") {
    stream.progress("Planning: the strongest machine is reading the code. Nothing is changed until you approve the plan.");
  }
}

interface ClientTools {
  clientTools: vscode.LanguageModelToolInformation[];
  clientToolNames: Set<string>;
}

/**
 * The VS Code Language Model Tools this turn offers the model as client tools. That includes tools from any configured
 * MCP server (VS Code surfaces MCP-provided tools through this same registry) as well as ones any other extension
 * registers. The AG-UI protocol already has a first-class concept of client-declared tools (the `tools` field of the
 * request): if the model calls one, the backend streams the call and stops the run rather than trying to execute it
 * itself, waiting for a follow-up request with the result. The extension's own tools are for Copilot, to hand a plan to
 * the fleet: the fleet has propose_plan itself, so they are left out. A tool that duplicates one of the fleet's own MCP
 * tools is left out too.
 */
export async function clientToolsForTurn(ownTools: ReadonlySet<string>): Promise<ClientTools> {
  const availableClientTools = vscode.lm.tools.filter((tool) => !ownTools.has(tool.name));
  const duplicateTools = duplicateFleetMcpToolNames(availableClientTools, await loadFleetMcpTools());
  const clientTools = availableClientTools.filter((tool) => !duplicateTools.has(tool.name));
  const clientToolNames = new Set(clientTools.map((tool) => tool.name));
  return { clientTools, clientToolNames };
}

/** The workspace's custom instructions as the system message that leads the conversation, or null when there are none. */
export function instructionsMessageFor(instructions: { path: string; text: string } | null, idPrefix: string): WireMessage | null {
  return instructions
    ? {
        id: `${idPrefix}-instructions`,
        role: "system",
        content: `${INSTRUCTIONS_PREFIX} (${instructions.path}):\n\n${instructions.text}`,
      }
    : null;
}

/** The user's message of this turn: the prompt, the copied rest of the chat and the editor context, in that order. */
export function buildTurnMessage(
  prompt: string,
  otherTurns: string | null,
  editorContext: string | null,
  continued: boolean,
  idPrefix: string,
): WireMessage {
  const text = prompt.trim() || "Carry out the plan worked out earlier in this chat.";
  const otherTurnsFence = otherTurns ? toolOutputFence(otherTurns) : "";
  const otherTurnsBlock = otherTurns
    ? "Earlier in this VS Code chat, in turns @fleet was not part of (for example with GitHub Copilot). The user may be " +
      `referring to it, for example to a plan worked out there:\n${otherTurnsFence}text\n${otherTurns}\n${otherTurnsFence}`
    : null;
  return {
    id: continued ? `${idPrefix}-${shortId()}` : randomId(),
    role: "user",
    content: [text, otherTurnsBlock, editorContext].filter((part): part is string => !!part).join("\n\n---\n"),
  };
}

/**
 * The messages of the first round. A continued chat replays the fleet's saved transcript, so turns made in the web UI are
 * part of it and are kept when this chat saves. An ordinary chat (or one whose record is gone) uses VS Code's history.
 */
export async function conversationFor(
  contextId: string,
  continued: boolean,
  instructionsMessage: WireMessage | null,
  turn: WireMessage,
  history: readonly HistoryTurn[],
): Promise<WireMessage[]> {
  let messages: WireMessage[] | null = continued ? continuedMessages(await loadTranscript(contextId), instructionsMessage, turn) : null;
  if (!messages) {
    messages = [...(instructionsMessage ? [instructionsMessage] : []), ...buildHistory(history), turn];
    stableMessageIds(contextId, messages);
  }
  return messages;
}

/**
 * Mirrors the finished conversation into the backend's session list (see saveSession). Nothing is saved when the fleet
 * said nothing. A continued chat keeps the conversation's own title.
 */
export function saveFinishedTurn(contextId: string, continued: boolean, idPrefix: string, messages: WireMessage[], assistantText: string): void {
  if (!assistantText) {
    return;
  }
  const answer: WireMessage = {
    id: continued ? `${idPrefix}-${shortId()}` : `${idPrefix}-m${messages.length}`,
    role: "assistant",
    content: assistantText,
  };
  void saveSession(contextId, [...messages, answer], continued ? null : deriveTitle(messages));
}
