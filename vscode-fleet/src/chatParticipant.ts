import * as vscode from "vscode";
import { buildEditorContext, loadCustomInstructions } from "./chatContext";
import type { TurnRun } from "./chatTurnRun";
import { runToolRounds } from "./chatToolRounds";
import {
  announcePlanning,
  buildTurnMessage,
  chatIdentity,
  clientToolsForTurn,
  conversationFor,
  instructionsMessageFor,
  isBarePlanRequest,
  planModeFor,
  readOtherTurns,
  saveFinishedTurn,
} from "./chatTurnSetup";
import { showStatusInChat } from "./planStatusChat";

// The @fleet chat participant: answers a chat request by streaming the fleet's reply, runs the VS Code tools the fleet
// asks for, and saves the conversation so that a continued chat picks it up again. The steps of the handler are below in
// order; the setup steps live in chatTurnSetup.ts and the tool rounds in chatToolRounds.ts.

/**
 * The name of the language model tool that hands a finished plan to the fleet, for Copilot and any other chat model in
 * VS Code. A plan written with a strong model then runs overnight on the user's own machines, each step checked by the fleet.
 */
export const RUN_PLAN_TOOL = "agentFleet_runPlan";

/** The name of the language model tool that reports how a plan on the fleet is going. */
export const PLAN_STATUS_TOOL = "agentFleet_planStatus";

const OWN_TOOLS = new Set([RUN_PLAN_TOOL, PLAN_STATUS_TOOL]);

const BARE_PLAN_HELP =
  "Say what to plan, for example `@fleet /plan add input validation to the signup form in C:\\projects\\shop`. " +
  "The strongest machine explores the code and proposes a plan; approve it and the fleet carries it out in the background, " +
  "each step on a machine that suits it and checked before the next starts. `@fleet /status` shows how it is going. " +
  "If you worked out a plan with Copilot earlier in this chat, `@fleet /plan` alone hands that plan to the fleet.";

/** The handler of the @fleet chat participant: runs one turn of a fleet chat, or answers /status and /plan. */
export const fleetChatHandler: vscode.ChatRequestHandler = async (request, chatContext, stream, token) => {
  // Step 1: the chat's durable context, handed back as the result metadata of every return below.
  const { contextId, continued } = chatIdentity(chatContext.history);
  const metadata: Record<string, unknown> = { fleetContextId: contextId, fleetContinued: continued };
  const chatResult: vscode.ChatResult = { metadata };
  const idPrefix = contextId.slice(0, 8);

  // Exit A: "/status" only shows the plan report.
  if (request.command === "status") {
    await showStatusInChat(stream);
    return chatResult;
  }

  // Step 2: the rest of the chat, when VS Code gives it. Step 3: plan mode, and whether an earlier plan is handed over.
  const otherTurns = await readOtherTurns(request.prompt, chatContext.history);
  const { handover, planMode } = planModeFor(request.command, request.prompt, chatContext.history, otherTurns);
  metadata.fleetPlanMode = planMode;

  // Exit B: "/plan" with nothing to plan.
  if (isBarePlanRequest(request.command, request.prompt, otherTurns)) {
    stream.markdown(BARE_PLAN_HELP);
    return chatResult;
  }

  // Step 4: the progress line, then the "Watch it live" button while plan mode is on.
  announcePlanning(stream, request.command, handover, otherTurns);
  if (planMode) {
    stream.button({ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, contextId] });
  }

  // Step 5: the VS Code tools the fleet may ask for. Step 6: the workspace's instructions and the editor context.
  const { clientTools, clientToolNames } = await clientToolsForTurn(OWN_TOOLS);
  const instructionsMessage = instructionsMessageFor(await loadCustomInstructions(), idPrefix);
  const editorContext = await buildEditorContext(request);

  // Step 7: the user's message of this turn, and the conversation it is sent in.
  const turn = buildTurnMessage(request.prompt, otherTurns, editorContext, continued, idPrefix);
  const messages = await conversationFor(contextId, continued, instructionsMessage, turn, chatContext.history);

  // Steps 8 and 9: the tool rounds. A stopped turn has already said why in the chat, and it is not saved.
  const run: TurnRun = {
    stream,
    token,
    toolInvocationToken: request.toolInvocationToken,
    threadId: contextId,
    planMode,
    clientTools,
    clientToolNames,
    messages,
    assistant: { text: "" },
  };
  if ((await runToolRounds(run)) === "stopped") {
    return chatResult;
  }

  // Step 10: save the conversation, with the fleet's answer as its last message.
  saveFinishedTurn(contextId, continued, idPrefix, messages, run.assistant.text);
  return chatResult;
};
