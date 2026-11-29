import * as vscode from "vscode";
import { randomUUID } from "node:crypto";
import { backendUrl } from "./backend";
import { takePendingContinuation } from "./chatContinuation";
import { watchChatApprovals } from "./chatApprovals";
import { buildEditorContext, buildHistory, loadCustomInstructions, readWholeChat, responseText } from "./chatContext";
import { showPlanProposal, showToolResult } from "./chatRender";
import { INSTRUCTIONS_PREFIX, type WireMessage, asksToRunPlan, continuedMessages, otherChatTurns } from "./fleetLink";
import { toAGUITool } from "./languageModelProvider";
import { duplicateFleetMcpToolNames, loadFleetMcpTools } from "./mcpTools";
import { showStatusInChat } from "./planApi";
import { deriveTitle, fleetChatFromHistory, loadTranscript, saveSession, stableMessageIds } from "./sessions";
import { type ToolCallState, clip, errorText, randomId, toolOutputFence, toolResultText } from "./text";

// The @fleet chat participant: answers a chat request by streaming the fleet's reply, runs the VS Code tools the fleet
// asks for, and saves the conversation so that a continued chat picks it up again.

const MAX_TOOL_ROUNDS = 6;

// Tools for Copilot (and any other chat model in VS Code): hand a finished plan to the fleet, and ask how it is going.
// A plan written with a strong model then runs overnight on the user's own machines, each step checked by the fleet.
export const RUN_PLAN_TOOL = "agentFleet_runPlan";

export const PLAN_STATUS_TOOL = "agentFleet_planStatus";

const OWN_TOOLS = new Set([RUN_PLAN_TOOL, PLAN_STATUS_TOOL]);

export const fleetChatHandler: vscode.ChatRequestHandler = async (request, chatContext, stream, token) => {
  // The chat's durable context: the one this chat already has, the one picked with "Continue a fleet chat"
  // for the next new chat, or a new one. Every return below hands it back as result metadata so the next
  // turn of this chat finds it in its history.
  const known = fleetChatFromHistory(chatContext.history);
  const pending = known ? undefined : takePendingContinuation();
  let contextId: string;
  let continued: boolean;
  if (known) {
    ({ contextId, continued } = known);
  } else if (pending) {
    contextId = pending.id;
    continued = true;
  } else {
    contextId = randomUUID();
    continued = false;
  }
  const metadata: Record<string, unknown> = { fleetContextId: contextId, fleetContinued: continued };
  const chatResult: vscode.ChatResult = { metadata };
  const idPrefix = contextId.slice(0, 8);

  if (request.command === "status") {
    await showStatusInChat(stream);
    return chatResult;
  }

  // The turns of this chat that @fleet was not part of, such as a plan worked out with GitHub Copilot. Read before
  // anything is written to this response, so the copied chat ends with this request.
  const fleetTurns = chatContext.history.map((turn) => (turn instanceof vscode.ChatRequestTurn ? turn.prompt : responseText(turn)));
  const wholeChat = await readWholeChat();
  const otherTurns = wholeChat ? otherChatTurns(wholeChat, request.prompt, fleetTurns) : null;

  // "/plan" turns plan mode on for this chat only (the web UI's switch stays as it is), and it stays on for the
  // rest of the chat, so "change step 2" or "how is it going?" after the plan are still about the plan. Asking
  // @fleet to run a plan from earlier in the chat ("run the plan above") is the same as "/plan".
  const handover = otherTurns !== null && (request.command === "plan" || asksToRunPlan(request.prompt));
  const planMode =
    request.command === "plan" ||
    handover ||
    chatContext.history.some(
      (turn) =>
        (turn instanceof vscode.ChatRequestTurn && turn.command === "plan") ||
        (turn instanceof vscode.ChatResponseTurn && (turn.result?.metadata as { fleetPlanMode?: unknown } | undefined)?.fleetPlanMode === true),
    );
  metadata.fleetPlanMode = planMode;
  if (request.command === "plan" && !request.prompt.trim() && !otherTurns) {
    stream.markdown(
      "Say what to plan, for example `@fleet /plan add input validation to the signup form in C:\\projects\\shop`. " +
        "The strongest machine explores the code and proposes a plan; approve it and the fleet carries it out in the background, " +
        "each step on a machine that suits it and checked before the next starts. `@fleet /status` shows how it is going. " +
        "If you worked out a plan with Copilot earlier in this chat, `@fleet /plan` alone hands that plan to the fleet.",
    );
    return chatResult;
  }
  if (otherTurns) {
    stream.progress(
      handover
        ? "Handing the plan from this chat to the fleet: the strongest machine checks it against the code and turns it into steps for your machines. Nothing is changed until you approve."
        : "Read the rest of this chat too (the turns @fleet was not part of).",
    );
  } else if (request.command === "plan") {
    stream.progress("Planning: the strongest machine is reading the code. Nothing is changed until you approve the plan.");
  }
  // While the strongest machine works out a plan there is nothing in the chat for minutes: the live view shows the
  // files it reads as it goes, then the plan, then its run.
  if (planMode) {
    stream.button({ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [null, contextId] });
  }

  // Every VS Code Language Model Tool currently available - this includes tools
  // from any configured MCP server (VS Code surfaces MCP-provided tools through
  // this same registry) as well as ones any other extension registers. The AG-UI
  // protocol already has a first-class concept of client-declared tools (the
  // `tools` field below): if the model calls one, the backend streams the call
  // and stops the run rather than trying to execute it itself, waiting for a
  // follow-up request with the result - confirmed directly against the running
  // backend before relying on it here.
  // This extension's own tools are for Copilot, to hand a plan to the fleet: the fleet has propose_plan itself.
  const availableClientTools = vscode.lm.tools.filter((tool) => !OWN_TOOLS.has(tool.name));
  const duplicateTools = duplicateFleetMcpToolNames(availableClientTools, await loadFleetMcpTools());
  const clientTools = availableClientTools.filter((tool) => !duplicateTools.has(tool.name));
  const clientToolNames = new Set(clientTools.map((tool) => tool.name));

  const instructions = await loadCustomInstructions();
  const instructionsMessage: WireMessage | null = instructions
    ? { id: `${idPrefix}-instructions`, role: "system", content: `${INSTRUCTIONS_PREFIX} (${instructions.path}):\n\n${instructions.text}` }
    : null;
  const editorContext = await buildEditorContext(request);
  const prompt = request.prompt.trim() || "Carry out the plan worked out earlier in this chat.";
  const otherTurnsFence = otherTurns ? toolOutputFence(otherTurns) : "";
  const otherTurnsBlock = otherTurns
    ? "Earlier in this VS Code chat, in turns @fleet was not part of (for example with GitHub Copilot). The user may be " +
      `referring to it, for example to a plan worked out there:\n${otherTurnsFence}text\n${otherTurns}\n${otherTurnsFence}`
    : null;
  const turn: WireMessage = {
    id: continued ? `${idPrefix}-${randomUUID().slice(0, 8)}` : randomId(),
    role: "user",
    content: [prompt, otherTurnsBlock, editorContext].filter((part): part is string => !!part).join("\n\n---\n"),
  };

  // A continued chat replays the fleet's saved transcript, so turns made in the web UI are part of it and
  // are kept when this chat saves. An ordinary chat (or one whose record is gone) uses VS Code's history.
  let messages: WireMessage[] | null = continued ? continuedMessages(await loadTranscript(contextId), instructionsMessage, turn) : null;
  if (!messages) {
    messages = [...(instructionsMessage ? [instructionsMessage] : []), ...buildHistory(chatContext.history), turn];
    stableMessageIds(contextId, messages);
  }
  const threadId = contextId;
  let assistantText = "";

  for (let round = 0; round < MAX_TOOL_ROUNDS; round++) {
    const runId = randomId();
    const stopApprovals = watchChatApprovals(threadId, token);
    let response: globalThis.Response;
    try {
      response = await fetch(backendUrl(), {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({
          threadId,
          runId,
          tools: clientTools.map(toAGUITool),
          // buildEditorContext already carries this path for @fleet. Avoid duplicating it in a system-context block.
          context: [],
          // "/plan" earlier in this chat: plan mode for this chat only, whatever the web UI's switch says.
          forwardedProps: planMode ? { fleetSurface: "vscode", fleetPlanMode: true } : { fleetSurface: "vscode" },
          state: {},
          messages,
        }),
      });
    } catch (error) {
      stopApprovals();
      stream.markdown(
        `Could not reach the fleet backend at ${backendUrl()} - is it running? Check the "agentFleet.backendUrl" setting if VS Code is on a different machine.\n\n${error}`,
      );
      return chatResult;
    }

    if (!response.ok || !response.body) {
      stopApprovals();
      const details = (await response.text().catch(() => "")).trim();
      stream.markdown(`Fleet backend returned HTTP ${response.status}${details ? `:\n\n${clip(details, 1200)}` : "."}`);
      return chatResult;
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    const pendingClientToolCalls: ToolCallState[] = [];
    const toolCalls = new Map<string, ToolCallState>();
    let cancelled = false;
    let streamFailed = false;

    try {
      while (true) {
        if (token.isCancellationRequested) {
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

          switch (event.type) {
            case "TEXT_MESSAGE_CONTENT":
              if (typeof event.delta === "string") {
                assistantText += event.delta;
                stream.markdown(event.delta);
              }
              break;
            case "TOOL_CALL_START": {
              const name = typeof event.toolCallName === "string" ? event.toolCallName : "";
              const id = typeof event.toolCallId === "string" ? event.toolCallId : randomId();
              const call = { id, name, argsText: "" };
              toolCalls.set(id, call);
              if (clientToolNames.has(name)) {
                pendingClientToolCalls.push(call);
              } else {
                stream.progress(`Running ${name || "a tool"}...`);
              }
              break;
            }
            case "TOOL_CALL_RESULT": {
              const id = typeof event.toolCallId === "string" ? event.toolCallId : "";
              const call = toolCalls.get(id);
              if (call?.name === "propose_plan") {
                showPlanProposal(stream, toolResultText(event.content));
              } else if (call && !clientToolNames.has(call.name)) {
                showToolResult(stream, call.name, call.argsText, event.content);
              }
              break;
            }
            case "TOOL_CALL_ARGS":
              if (typeof event.toolCallId === "string" && typeof event.delta === "string") {
                const call = toolCalls.get(event.toolCallId);
                if (call) call.argsText += event.delta;
              }
              break;
            case "RUN_ERROR":
              stream.markdown(`\n\n**Fleet error:** ${JSON.stringify(event.message ?? event)}`);
              return chatResult;
            default:
              break; // RUN_STARTED, TEXT_MESSAGE_START/END, TOOL_CALL_END/RESULT, RUN_FINISHED
          }
        }
      }
    } catch (error) {
      if (token.isCancellationRequested || (error instanceof Error && error.name === "AbortError")) {
        cancelled = true;
      } else {
        streamFailed = true;
        stream.markdown(`\n\n**Agent Fleet stream error:** ${clip(errorText(error), 1600)}\n\nUse @fleet /status to check whether a plan is still running.`);
      }
    } finally {
      stopApprovals();
      reader.releaseLock();
    }

    if (cancelled || streamFailed) {
      return chatResult;
    }

    if (pendingClientToolCalls.length === 0) {
      // No VS Code-side tool to fulfill - the backend either finished normally
      // or handled every tool call itself. Done.
      break;
    }

    for (const call of pendingClientToolCalls) {
      let resultText: string;
      try {
        const args: object = call.argsText ? JSON.parse(call.argsText) : {};
        stream.progress(`Running ${call.name} (VS Code tool)...`);
        const result = await vscode.lm.invokeTool(
          call.name,
          { input: args, toolInvocationToken: request.toolInvocationToken },
          token,
        );
        resultText = result.content
          .map((part) => (part instanceof vscode.LanguageModelTextPart ? part.value : ""))
          .join("");
      } catch (error) {
        resultText = `Error running tool "${call.name}": ${error}`;
      }

      showToolResult(stream, call.name, call.argsText, resultText);
      messages.push({
        id: randomId(),
        role: "tool",
        content: resultText,
        toolCallId: call.id,
      });
    }
    // Loop again: send the tool result back so the model can continue.
  }

  if (assistantText) {
    const answer: WireMessage = {
      id: continued ? `${idPrefix}-${randomUUID().slice(0, 8)}` : `${idPrefix}-m${messages.length}`,
      role: "assistant",
      content: assistantText,
    };
    // A continued chat keeps the conversation's own title.
    void saveSession(contextId, [...messages, answer], continued ? null : deriveTitle(messages));
  }

  return chatResult;
};

