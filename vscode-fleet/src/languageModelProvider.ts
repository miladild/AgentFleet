import * as vscode from "vscode";
import { randomUUID } from "node:crypto";
import { type ReplyBody, backendUrl, failureDetails, postToFleet } from "./backend";
import { watchChatApprovals } from "./chatApprovals";
import { type FleetMessage } from "./chatContext";
import { modelPickerLink } from "./chatContinuation";
import { type PickerRouting, pickerMessageId, routePickerRequest, workspaceContext } from "./fleetLink";
import { type ReplyState, streamReply } from "./languageModelReply";
import { CONTEXT_MIME, contextIdFromRequestMessages, stableMessageIds } from "./sessions";
import { clip, errorText } from "./text";
import { fleetRunRequest } from "./aguiRequest";

// The fleet as a chat model named Fleet Router: VS Code sends a chat request here, and the fleet's streamed answer and
// tool calls come back as VS Code's own response parts (see languageModelReply.ts). Tools that VS Code runs are handed
// back to it to run.

/** Re-exported for the callers that build the tool list of a request (see aguiRequest.ts). */
export { toAGUITool } from "./aguiRequest";

const fleetChatModel: vscode.LanguageModelChatInformation = {
  id: "fleet-router",
  name: "Fleet Router",
  family: "agent-fleet",
  version: "1",
  tooltip: "Routes requests through your local Agent Fleet backend.",
  detail: "Agent Fleet · local routing",
  maxInputTokens: 32768,
  maxOutputTokens: 8192,
  capabilities: { toolCalling: true, imageInput: false },
};

const REQUIRED_TOOL_CALL_NOTE =
  "The caller requires a tool call. Before giving a final answer, call one of the tools listed in this request.";

function languageModelMessageText(message: vscode.LanguageModelChatRequestMessage): string {
  const parts: string[] = [];
  for (const part of message.content) {
    if (part instanceof vscode.LanguageModelTextPart) {
      parts.push(part.value);
    } else if (part instanceof vscode.LanguageModelToolCallPart) {
      parts.push(`Previous tool call (${part.name}):\n${JSON.stringify(part.input)}`);
    } else if (part instanceof vscode.LanguageModelToolResultPart) {
      const result = part.content
        .map((item) => (item instanceof vscode.LanguageModelTextPart ? item.value : ""))
        .filter(Boolean)
        .join("\n");
      parts.push(`Result from previous tool call ${part.callId}:\n${result || "(no text result)"}`);
    } else {
      // This provider advertises no image support. Preserve readable text parts and
      // leave unsupported binary data out of the request.
      const value = (part as { value?: unknown }).value;
      if (typeof value === "string") parts.push(value);
    }
  }
  return parts.join("\n\n");
}

// The request's messages as the fleet gets them: their text, with a note first when VS Code requires a tool call.
function fleetMessagesFor(requestMessages: readonly vscode.LanguageModelChatRequestMessage[], toolMode: vscode.LanguageModelChatToolMode): FleetMessage[] {
  const messages: FleetMessage[] = requestMessages.flatMap((message) => {
    const content = languageModelMessageText(message);
    if (!content.trim()) return [];
    return [{
      id: randomUUID(),
      role: message.role === vscode.LanguageModelChatMessageRole.Assistant ? "assistant" : "user",
      content,
    }];
  });
  if (toolMode === vscode.LanguageModelChatToolMode.Required) {
    messages.unshift({ id: randomUUID(), role: "system", content: REQUIRED_TOOL_CALL_NOTE });
  }
  return messages;
}

// Durable context for the model picker: a link set with "Continue a fleet chat" (explicit), or the opt-in carrier
// (agentFleet.contextCarrier: the id rides in an invisible data part, which must be verified per VS Code build).
// Without either the call is not journaled (a thread id that is not a hyphenated GUID opts out), so title-generation
// and other side requests never create contexts.
function routeRequest(requestMessages: readonly vscode.LanguageModelChatRequestMessage[]): PickerRouting {
  const carrierEnabled = vscode.workspace.getConfiguration("agentFleet").get<boolean>("contextCarrier", false);
  return routePickerRequest({
    carrierEnabled,
    carriedId: carrierEnabled ? contextIdFromRequestMessages(requestMessages) : null,
    linkedId: modelPickerLink()?.id ?? null,
    newId: randomUUID,
  });
}

// Message ids that do not change between turns, so a replayed message is not recorded twice: content-based for a picker
// chat that joins a conversation, index-based for a chat with its own context.
function stampMessageIds(routing: PickerRouting, messages: FleetMessage[]): void {
  if (routing.journalOnly) {
    for (const message of messages) message.id = pickerMessageId(message.role, message.content);
  } else if (routing.contextId) {
    stableMessageIds(routing.contextId, messages);
  }
}

// Posts the request and returns the reply's stream. A failed answer throws, and the caller shows the error in the chat.
async function postChatRequest(
  tools: readonly vscode.LanguageModelChatTool[],
  messages: FleetMessage[],
  routing: PickerRouting,
  signal: AbortSignal,
): Promise<ReplyBody> {
  const response = await postToFleet(
    fleetRunRequest({
      threadId: routing.threadId,
      runId: randomUUID(),
      tools,
      context: workspaceContext(backendUrl(), vscode.workspace.workspaceFolders?.map((folder) => folder.uri) ?? []),
      // "journal": this chat joined a conversation; record it without replacing that conversation's
      // transcript with VS Code's (the backend hands the model the conversation's latest turns instead).
      forwardedProps: routing.journalOnly ? { fleetSurface: "vscode-model", fleetTranscript: "journal" } : { fleetSurface: "vscode-model" },
      messages,
    }),
    signal,
  );

  if (!response.ok || !response.body) {
    const details = await failureDetails(response);
    throw new Error(`Fleet backend returned HTTP ${response.status}${details ? `: ${clip(details, 1200)}` : "."}`);
  }
  return response.body;
}

/**
 * The "Fleet Router" chat model that VS Code lists under the language models. Its requests go to the fleet backend, and
 * the backend's answer is shown as the model's answer.
 */
export class FleetLanguageModelProvider implements vscode.LanguageModelChatProvider {
  provideLanguageModelChatInformation(): vscode.ProviderResult<vscode.LanguageModelChatInformation[]> {
    return [fleetChatModel];
  }

  async provideLanguageModelChatResponse(
    _model: vscode.LanguageModelChatInformation,
    requestMessages: readonly vscode.LanguageModelChatRequestMessage[],
    options: vscode.ProvideLanguageModelChatResponseOptions,
    progress: vscode.Progress<vscode.LanguageModelResponsePart>,
    token: vscode.CancellationToken,
  ): Promise<void> {
    const tools = options.tools ?? [];
    if (options.toolMode === vscode.LanguageModelChatToolMode.Required && tools.length === 0) {
      throw new Error("Fleet Router received a required tool call, but VS Code supplied no tools.");
    }

    const messages = fleetMessagesFor(requestMessages, options.toolMode);
    const routing = routeRequest(requestMessages);
    stampMessageIds(routing, messages);

    const controller = new AbortController();
    const cancellation = token.onCancellationRequested(() => controller.abort());
    const stopApprovals = watchChatApprovals(routing.threadId, token);
    try {
      const body = await postChatRequest(tools, messages, routing, controller.signal);
      const state: ReplyState = {
        progress,
        clientToolNames: new Set(tools.map((tool) => tool.name)),
        calls: new Map(),
        emitted: new Set(),
      };
      const completed = await streamReply(body, token, state);
      if (completed && routing.carrierId) {
        progress.report(vscode.LanguageModelDataPart.json({ fleetContextId: routing.carrierId }, CONTEXT_MIME));
      }
    } catch (error) {
      if (token.isCancellationRequested || (error instanceof Error && error.name === "AbortError")) return;
      progress.report(new vscode.LanguageModelTextPart(`\n\nAgent Fleet error: ${clip(errorText(error), 1600)}`));
    } finally {
      stopApprovals();
      cancellation.dispose();
    }
  }

  provideTokenCount(
    _model: vscode.LanguageModelChatInformation,
    text: string | vscode.LanguageModelChatRequestMessage,
  ): Thenable<number> {
    const value = typeof text === "string" ? text : languageModelMessageText(text);
    return Promise.resolve(Math.ceil(value.length / 4));
  }
}
