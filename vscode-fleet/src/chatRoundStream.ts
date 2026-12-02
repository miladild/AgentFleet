import { type ReplyBody, parseSseEvent } from "./backend";
import { showPlanProposal, showToolResult } from "./chatRender";
import type { TurnRun } from "./chatToolRounds";
import { readSseLines } from "./sseLines";
import { type ToolCallState, clip, errorText, randomId, toolResultText } from "./text";

// Reads one round of a @fleet turn: the fleet's streamed answer, written to the chat as it comes, and the VS Code tool
// calls it asks for. The tool loop that runs them is in chatToolRounds.ts.

// The tool calls of one round, as the stream announces them.
interface RoundCalls {
  pendingClientToolCalls: ToolCallState[];
  toolCalls: Map<string, ToolCallState>;
}

/**
 * Reads one round's server-sent events until the reply ends, and writes its text, tool progress and plan proposals to the
 * chat as they come. Returns the VS Code tool calls the fleet asked for, or null when the reply stopped in the chat (a run
 * error, a cancellation or a failed stream): the turn then stops. The approval watch of the round stops and the reader is
 * released however the read ends.
 */
export async function readRound(run: TurnRun, body: ReplyBody, stopApprovals: () => void): Promise<ToolCallState[] | null> {
  const calls: RoundCalls = { pendingClientToolCalls: [], toolCalls: new Map<string, ToolCallState>() };
  try {
    // A trailing line with no newline is dropped, and lines are kept as sent: the parser skips what it cannot read.
    const result = await readSseLines(body, run.token, (line) => applyLine(run, calls, line), { flushTrailing: false, trimEnd: false });
    return result === "done" ? calls.pendingClientToolCalls : null;
  } catch (error) {
    reportStreamFailure(run, error);
    return null;
  } finally {
    stopApprovals();
  }
}

// A cancelled request is not an error. Any other failure of the stream is written to the chat.
function reportStreamFailure(run: TurnRun, error: unknown): void {
  if (run.token.isCancellationRequested || (error instanceof Error && error.name === "AbortError")) {
    return;
  }
  run.stream.markdown(`\n\n**Agent Fleet stream error:** ${clip(errorText(error), 1600)}\n\nUse @fleet /status to check whether a plan is still running.`);
}

// Handles one line of the stream. "stop" ends the reply: the error is already written to the chat.
function applyLine(run: TurnRun, calls: RoundCalls, line: string): "continue" | "stop" {
  const event = parseSseEvent(line);
  return event === undefined ? "continue" : applyStreamEvent(run, calls, event);
}

// Handles one parsed event. "stop" ends the reply: the error is already written to the chat.
function applyStreamEvent(run: TurnRun, calls: RoundCalls, event: Record<string, unknown>): "continue" | "stop" {
  switch (event.type) {
    case "TEXT_MESSAGE_CONTENT":
      if (typeof event.delta === "string") {
        run.assistant.text += event.delta;
        run.stream.markdown(event.delta);
      }
      return "continue";
    case "TOOL_CALL_START":
      startToolCall(run, calls, event);
      return "continue";
    case "TOOL_CALL_RESULT":
      showToolCallResult(run, calls, event);
      return "continue";
    case "TOOL_CALL_ARGS":
      if (typeof event.toolCallId === "string" && typeof event.delta === "string") {
        const call = calls.toolCalls.get(event.toolCallId);
        if (call) call.argsText += event.delta;
      }
      return "continue";
    case "RUN_ERROR":
      run.stream.markdown(`\n\n**Fleet error:** ${JSON.stringify(event.message ?? event)}`);
      return "stop";
    default:
      return "continue"; // RUN_STARTED, TEXT_MESSAGE_START/END, TOOL_CALL_END, RUN_FINISHED: nothing to show.
  }
}

// A tool call starts: a VS Code tool is queued to run after the round, and any other tool shows its progress line.
function startToolCall(run: TurnRun, calls: RoundCalls, event: Record<string, unknown>): void {
  const name = typeof event.toolCallName === "string" ? event.toolCallName : "";
  const id = typeof event.toolCallId === "string" ? event.toolCallId : randomId();
  const call: ToolCallState = { id, name, argsText: "" };
  calls.toolCalls.set(id, call);
  if (run.clientToolNames.has(name)) {
    calls.pendingClientToolCalls.push(call);
  } else {
    run.stream.progress(`Running ${name || "a tool"}...`);
  }
}

// A tool's result: a plan proposal is shown with its buttons, and a fleet tool shows its output.
function showToolCallResult(run: TurnRun, calls: RoundCalls, event: Record<string, unknown>): void {
  const id = typeof event.toolCallId === "string" ? event.toolCallId : "";
  const call = calls.toolCalls.get(id);
  if (call?.name === "propose_plan") {
    showPlanProposal(run.stream, toolResultText(event.content));
  } else if (call && !run.clientToolNames.has(call.name)) {
    showToolResult(run.stream, call.name, call.argsText, event.content);
  }
}
