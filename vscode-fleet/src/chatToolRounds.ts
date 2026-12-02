import * as vscode from "vscode";
import { type ReplyBody, backendUrl, failureDetails, postToFleet } from "./backend";
import { watchChatApprovals } from "./chatApprovals";
import { readRound } from "./chatRoundStream";
import { showToolResult } from "./chatRender";
import { type WireMessage } from "./fleetLink";
import { fleetRunRequest } from "./aguiRequest";
import { type ToolCallState, clip, randomId } from "./text";

// The tool loop of one @fleet turn. Each round posts the conversation to the fleet and reads its streamed answer (see
// chatRoundStream.ts). When the fleet asks for a tool that VS Code runs, that tool runs here and its result joins the
// conversation for the next round.

// The most rounds one turn may take. The tool of the last round still runs, but its result is only sent on if another
// round follows, so it is kept in the saved conversation and never reaches the fleet.
const MAX_TOOL_ROUNDS = 6;

/** What one turn works with, from the request and the setup steps. */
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

/**
 * Runs the rounds of one turn. Each round streams the fleet's reply; when the fleet asks for VS Code tools, they are run
 * and their results sent on in the next round. The loop ends at the first round that asks for no tools, or after
 * MAX_TOOL_ROUNDS rounds. Returns "stopped" when the reply ended in the chat (a failed stream, a cancellation or a run
 * error), otherwise "finished".
 */
export async function runToolRounds(run: TurnRun): Promise<RoundsEnd> {
  for (let round = 0; round < MAX_TOOL_ROUNDS; round++) {
    const runId = randomId();
    const stopApprovals = watchChatApprovals(run.threadId, run.token);
    const body = await postRound(run, runId, stopApprovals);
    if (!body) {
      return "stopped";
    }

    const clientToolCalls = await readRound(run, body, stopApprovals);
    if (clientToolCalls === null) {
      return "stopped";
    }
    if (clientToolCalls.length === 0) {
      // No VS Code-side tool to fulfill - the backend either finished normally
      // or handled every tool call itself. Done.
      break;
    }

    await runClientToolCalls(run, clientToolCalls);
    // Loop again: send the tool result back so the model can continue.
  }
  return "finished";
}

function roundRequestBody(run: TurnRun, runId: string) {
  return fleetRunRequest({
    threadId: run.threadId,
    runId,
    tools: run.clientTools,
    // buildEditorContext already carries this path for @fleet. Avoid duplicating it in a system-context block.
    context: [],
    // "/plan" earlier in this chat: plan mode for this chat only, whatever the web UI's switch says.
    forwardedProps: run.planMode ? { fleetSurface: "vscode", fleetPlanMode: true } : { fleetSurface: "vscode" },
    messages: run.messages,
  });
}

// Posts one round. Returns the reply's stream, or null after the failure has been written to the chat.
// No time limit on purpose: a turn can wait many minutes for a model, so this call does not use backendFetch's limit.
async function postRound(run: TurnRun, runId: string, stopApprovals: () => void): Promise<ReplyBody | null> {
  let response: Response;
  try {
    response = await postToFleet(roundRequestBody(run, runId));
  } catch (error) {
    stopApprovals();
    run.stream.markdown(
      `Could not reach the fleet backend at ${backendUrl()} - is it running? Check the "agentFleet.backendUrl" setting if VS Code is on a different machine.\n\n${error}`,
    );
    return null;
  }

  if (!response.ok || !response.body) {
    stopApprovals();
    const details = await failureDetails(response);
    run.stream.markdown(`Fleet backend returned HTTP ${response.status}${details ? `:\n\n${clip(details, 1200)}` : "."}`);
    return null;
  }
  return response.body;
}

// Runs one VS Code tool and returns its text. A tool that fails, or whose arguments do not parse, returns the error as
// its text, so the fleet is told and the turn goes on.
async function invokeClientTool(run: TurnRun, call: ToolCallState): Promise<string> {
  try {
    const args: object = call.argsText ? JSON.parse(call.argsText) : {};
    run.stream.progress(`Running ${call.name} (VS Code tool)...`);
    const result = await vscode.lm.invokeTool(call.name, { input: args, toolInvocationToken: run.toolInvocationToken }, run.token);
    return result.content.map((part) => (part instanceof vscode.LanguageModelTextPart ? part.value : "")).join("");
  } catch (error) {
    return `Error running tool "${call.name}": ${error}`;
  }
}

// Runs the VS Code tools the fleet asked for, in order, and adds each result to the conversation as a tool message.
async function runClientToolCalls(run: TurnRun, calls: ToolCallState[]): Promise<void> {
  for (const call of calls) {
    const resultText = await invokeClientTool(run, call);
    showToolResult(run.stream, call.name, call.argsText, resultText);
    run.messages.push({
      id: randomId(),
      role: "tool",
      content: resultText,
      toolCallId: call.id,
    });
  }
}
