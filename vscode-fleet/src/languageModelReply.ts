import * as vscode from "vscode";
import { randomUUID } from "node:crypto";
import { type ReplyBody, parseSseEvent } from "./backend";
import { planMarkdown } from "./planApi";
import { type ToolCallState, toolResultText } from "./text";

// Turns the fleet's streamed reply into the parts VS Code shows for a Fleet Router response: text, and the tool calls that
// VS Code runs (handed back to it, once each, when complete).

// What one reply adds up to: where its parts go, which tools VS Code runs, and the tool calls seen so far.
export interface ReplyState {
  progress: vscode.Progress<vscode.LanguageModelResponsePart>;
  clientToolNames: ReadonlySet<string>;
  calls: Map<string, ToolCallState>;
  emitted: Set<string>;
}

function parseToolArguments(argsText: string): object {
  const parsed: unknown = argsText ? JSON.parse(argsText) : {};
  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
    throw new Error("Tool arguments must be a JSON object.");
  }
  return parsed as object;
}

// Hands one tool call to VS Code, once, when it is complete. A call whose arguments do not parse is reported as text.
function flushLanguageModelToolCall(state: ReplyState, call: ToolCallState): void {
  if (!state.clientToolNames.has(call.name) || state.emitted.has(call.id)) return;
  let input: object;
  try {
    input = parseToolArguments(call.argsText);
  } catch (error) {
    state.progress.report(new vscode.LanguageModelTextPart(`\n\nFleet returned invalid arguments for tool ${call.name}: ${error}`));
    state.emitted.add(call.id);
    return;
  }
  state.progress.report(new vscode.LanguageModelToolCallPart(call.id, call.name, input));
  state.emitted.add(call.id);
}

function startToolCall(state: ReplyState, event: Record<string, unknown>): void {
  const id = typeof event.toolCallId === "string" ? event.toolCallId : randomUUID();
  const name = typeof event.toolCallName === "string" ? event.toolCallName : "";
  state.calls.set(id, { id, name, argsText: "" });
}

function appendToolCallArgs(state: ReplyState, event: Record<string, unknown>): void {
  if (typeof event.toolCallId !== "string" || typeof event.delta !== "string") return;
  const call = state.calls.get(event.toolCallId);
  if (call) call.argsText += event.delta;
}

function endToolCall(state: ReplyState, event: Record<string, unknown>): void {
  if (typeof event.toolCallId !== "string") return;
  const call = state.calls.get(event.toolCallId);
  if (call) flushLanguageModelToolCall(state, call);
}

// The plan a propose_plan call returned, shown in the chat as markdown (the model otherwise only sees its summary).
function reportPlanResult(state: ReplyState, event: Record<string, unknown>): void {
  const id = typeof event.toolCallId === "string" ? event.toolCallId : "";
  if (state.calls.get(id)?.name !== "propose_plan") return;
  const plan = planMarkdown(toolResultText(event.content));
  if (plan) state.progress.report(new vscode.LanguageModelTextPart(`\n\n---\n\n${plan}\n\n`));
}

// Handles one event of the reply. A RUN_ERROR throws, which ends the request with the error shown in the chat.
function applyReplyEvent(state: ReplyState, event: Record<string, unknown>): void {
  switch (event.type) {
    case "TEXT_MESSAGE_CONTENT":
      if (typeof event.delta === "string") state.progress.report(new vscode.LanguageModelTextPart(event.delta));
      break;
    case "TOOL_CALL_START":
      startToolCall(state, event);
      break;
    case "TOOL_CALL_ARGS":
      appendToolCallArgs(state, event);
      break;
    case "TOOL_CALL_END":
      endToolCall(state, event);
      break;
    case "TOOL_CALL_RESULT":
      reportPlanResult(state, event);
      break;
    case "RUN_ERROR":
      throw new Error(`Fleet backend error: ${JSON.stringify(event.message ?? event)}`);
    default:
      break;
  }
}

function applyReplyLine(state: ReplyState, line: string): void {
  const event = parseSseEvent(line);
  if (event !== undefined) applyReplyEvent(state, event);
}

// Some AG-UI implementations omit TOOL_CALL_END on the final client-tool event, so the calls not yet handed over go now.
function flushAllToolCalls(state: ReplyState): void {
  for (const call of state.calls.values()) flushLanguageModelToolCall(state, call);
}

// Reads the reply until it ends. Returns false when the request was cancelled first.
export async function streamReply(body: ReplyBody, token: vscode.CancellationToken, state: ReplyState): Promise<boolean> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  try {
    while (true) {
      if (token.isCancellationRequested) {
        await reader.cancel();
        return false;
      }
      const { done, value } = await reader.read();
      if (done) break;
      buffer += decoder.decode(value, { stream: true });
      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";
      for (const line of lines) applyReplyLine(state, line.trimEnd());
    }
    buffer += decoder.decode();
    if (buffer) applyReplyLine(state, buffer.trimEnd());
    flushAllToolCalls(state);
    return true;
  } finally {
    reader.releaseLock();
  }
}
