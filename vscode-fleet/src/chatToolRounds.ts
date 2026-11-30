import * as vscode from "vscode";
import { backendUrl } from "./backend";
import { watchChatApprovals } from "./chatApprovals";
import { showPlanProposal, showToolResult } from "./chatRender";
import { type WireMessage } from "./fleetLink";
import { toAGUITool } from "./languageModelProvider";
import { type ToolCallState, clip, errorText, randomId, toolResultText } from "./text";

// The tool loop of one @fleet turn. Each round posts the conversation to the fleet and reads its streamed answer. When
// the fleet asks for a tool that VS Code runs, that tool runs here and its result joins the conversation for the next
// round.

// The most rounds one turn may take. The tool of the last round still runs, but its result is only sent on if another
// round follows, so it is kept in the saved conversation and never reaches the fleet.
const MAX_TOOL_ROUNDS = 6;

type ReplyBody = NonNullable<globalThis.Response["body"]>;

// What one turn works with, from the request and the setup steps.
export interface TurnRun {
  stream: vscode.ChatResponseStream;
  token: vscode.CancellationToken;
  toolInvocationToken: vscode.ChatRequest["toolInvocationToken"];
  threadId: string;
  planMode: boolean;
  clientTools: vscode.LanguageModelToolInformation[];
  clientToolNames: ReadonlySet<string>;
  messages: WireMessage[];
  // The fleet's text over all rounds, saved with the conversation when the turn finishes.
  assistant: { text: string };
}

// "stopped": the reply ended in the chat (a failure, a cancellation or a run error is already written), and the turn is
// not saved. "finished": the fleet has answered, and the turn can be saved.
type RoundsEnd = "stopped" | "finished";

export async function runToolRounds(run: TurnRun): Promise<RoundsEnd> {
  for (let round = 0; round < MAX_TOOL_ROUNDS; round++) {
    const runId = randomId();
    const stopApprovals = watchChatApprovals(run.threadId, run.token);
    const body = await postRound(run, runId, stopApprovals);
    if (!body) {
      return "stopped";
    }

    const read = await readRound(run, body, stopApprovals);
    if (read.stop) {
      return "stopped";
    }
    if (read.pendingClientToolCalls.length === 0) {
      // No VS Code-side tool to fulfill - the backend either finished normally
      // or handled every tool call itself. Done.
      break;
    }

    await runClientToolCalls(run, read.pendingClientToolCalls);
    // Loop again: send the tool result back so the model can continue.
  }
  return "finished";
}

// Posts one round. Returns the reply's stream, or null after the failure has been written to the chat.
// No time limit on purpose: a turn can wait many minutes for a model, so this call does not use backendFetch's limit.
async function postRound(run: TurnRun, runId: string, stopApprovals: () => void): Promise<ReplyBody | null> {
  let response: globalThis.Response;
  try {
    response = await fetch(backendUrl(), {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({
        threadId: run.threadId,
        runId,
        tools: run.clientTools.map(toAGUITool),
        // buildEditorContext already carries this path for @fleet. Avoid duplicating it in a system-context block.
        context: [],
        // "/plan" earlier in this chat: plan mode for this chat only, whatever the web UI's switch says.
        forwardedProps: run.planMode ? { fleetSurface: "vscode", fleetPlanMode: true } : { fleetSurface: "vscode" },
        state: {},
        messages: run.messages,
      }),
    });
  } catch (error) {
    stopApprovals();
    run.stream.markdown(
      `Could not reach the fleet backend at ${backendUrl()} - is it running? Check the "agentFleet.backendUrl" setting if VS Code is on a different machine.\n\n${error}`,
    );
    return null;
  }

  if (!response.ok || !response.body) {
    stopApprovals();
    const details = (await response.text().catch(() => "")).trim();
    run.stream.markdown(`Fleet backend returned HTTP ${response.status}${details ? `:\n\n${clip(details, 1200)}` : "."}`);
    return null;
  }
  return response.body;
}

interface RoundRead {
  // The reply ended in the chat (a run error, a cancellation or a failed stream): the turn stops.
  stop: boolean;
  pendingClientToolCalls: ToolCallState[];
}

// The tool calls of one round, as the stream announces them.
interface RoundCalls {
  pendingClientToolCalls: ToolCallState[];
  toolCalls: Map<string, ToolCallState>;
}

// Reads one round's server-sent events until the reply ends, and writes its text, tool progress and plan proposals to the
// chat as they come. The approval watch of the round stops and the reader is released however the read ends.
async function readRound(run: TurnRun, body: ReplyBody, stopApprovals: () => void): Promise<RoundRead> {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  const calls: RoundCalls = { pendingClientToolCalls: [], toolCalls: new Map<string, ToolCallState>() };
  let cancelled = false;
  let streamFailed = false;

  try {
    while (true) {
      if (run.token.isCancellationRequested) {
        await reader.cancel();
        cancelled = true;
        break;
      }

      const { done, value } = await reader.read();
      if (done) {
        break;
      }
      buffer += decoder.decode(value, { stream: true });

      const lines = buffer.split("\n");
      buffer = lines.pop() ?? "";

      for (const line of lines) {
        if (!line.startsWith("data:")) {
          continue;
        }
        const payload = line.slice(5).trim();
        if (!payload) {
          continue;
        }

        let event: Record<string, unknown>;
        try {
          event = JSON.parse(payload);
        } catch {
          continue; // Partial/malformed SSE chunk - wait for more data.
        }

        if (applyStreamEvent(run, calls, event) === "runError") {
          return { stop: true, pendingClientToolCalls: [] };
        }
      }
    }
  } catch (error) {
    if (run.token.isCancellationRequested || (error instanceof Error && error.name === "AbortError")) {
      cancelled = true;
    } else {
      streamFailed = true;
      run.stream.markdown(`\n\n**Agent Fleet stream error:** ${clip(errorText(error), 1600)}\n\nUse @fleet /status to check whether a plan is still running.`);
    }
  } finally {
    stopApprovals();
    reader.releaseLock();
  }

  if (cancelled || streamFailed) {
    return { stop: true, pendingClientToolCalls: [] };
  }
  return { stop: false, pendingClientToolCalls: calls.pendingClientToolCalls };
}

// Handles one parsed event. "runError" ends the reply: the error is already written to the chat.
function applyStreamEvent(run: TurnRun, calls: RoundCalls, event: Record<string, unknown>): "continue" | "runError" {
  switch (event.type) {
    case "TEXT_MESSAGE_CONTENT":
      if (typeof event.delta === "string") {
        run.assistant.text += event.delta;
        run.stream.markdown(event.delta);
      }
      return "continue";
    case "TOOL_CALL_START": {
      const name = typeof event.toolCallName === "string" ? event.toolCallName : "";
      const id = typeof event.toolCallId === "string" ? event.toolCallId : randomId();
      const call = { id, name, argsText: "" };
      calls.toolCalls.set(id, call);
      if (run.clientToolNames.has(name)) {
        calls.pendingClientToolCalls.push(call);
      } else {
        run.stream.progress(`Running ${name || "a tool"}...`);
      }
      return "continue";
    }
    case "TOOL_CALL_RESULT": {
      const id = typeof event.toolCallId === "string" ? event.toolCallId : "";
      const call = calls.toolCalls.get(id);
      if (call?.name === "propose_plan") {
        showPlanProposal(run.stream, toolResultText(event.content));
      } else if (call && !run.clientToolNames.has(call.name)) {
        showToolResult(run.stream, call.name, call.argsText, event.content);
      }
      return "continue";
    }
    case "TOOL_CALL_ARGS":
      if (typeof event.toolCallId === "string" && typeof event.delta === "string") {
        const call = calls.toolCalls.get(event.toolCallId);
        if (call) call.argsText += event.delta;
      }
      return "continue";
    case "RUN_ERROR":
      run.stream.markdown(`\n\n**Fleet error:** ${JSON.stringify(event.message ?? event)}`);
      return "runError";
    default:
      return "continue"; // RUN_STARTED, TEXT_MESSAGE_START/END, TOOL_CALL_END, RUN_FINISHED: nothing to show.
  }
}

// Runs the VS Code tools the fleet asked for, in order, and adds each result to the conversation as a tool message. A
// tool that fails or whose arguments do not parse is reported to the fleet as its result, and the turn goes on.
async function runClientToolCalls(run: TurnRun, calls: ToolCallState[]): Promise<void> {
  for (const call of calls) {
    let resultText: string;
    try {
      const args: object = call.argsText ? JSON.parse(call.argsText) : {};
      run.stream.progress(`Running ${call.name} (VS Code tool)...`);
      const result = await vscode.lm.invokeTool(call.name, { input: args, toolInvocationToken: run.toolInvocationToken }, run.token);
      resultText = result.content.map((part) => (part instanceof vscode.LanguageModelTextPart ? part.value : "")).join("");
    } catch (error) {
      resultText = `Error running tool "${call.name}": ${error}`;
    }

    showToolResult(run.stream, call.name, call.argsText, resultText);
    run.messages.push({
      id: randomId(),
      role: "tool",
      content: resultText,
      toolCallId: call.id,
    });
  }
}
