import * as vscode from "vscode";
import { randomUUID } from "node:crypto";
import { backendUrl } from "./backend";
import { watchChatApprovals } from "./chatApprovals";
import { type FleetMessage } from "./chatContext";
import { modelPickerLink } from "./chatContinuation";
import { pickerMessageId, routePickerRequest, workspaceContext } from "./fleetLink";
import { PLAN_MARKER } from "./planApi";
import { CONTEXT_MIME, contextIdFromRequestMessages, stableMessageIds } from "./sessions";
import { type ToolCallState, clip, errorText, toolResultText } from "./text";

// The fleet as a chat model named Fleet Router: VS Code sends a chat request here, and the fleet's streamed answer and
// tool calls come back as VS Code's own response parts. Tools that VS Code runs are handed back to it to run.

export function toAGUITool(tool: Pick<vscode.LanguageModelChatTool, "name" | "description" | "inputSchema">) {
  return {
    name: tool.name,
    description: tool.description,
    parameters: tool.inputSchema ?? { type: "object", properties: {} },
  };
}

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

function flushLanguageModelToolCall(
  call: ToolCallState,
  clientToolNames: ReadonlySet<string>,
  progress: vscode.Progress<vscode.LanguageModelResponsePart>,
  emitted: Set<string>,
): void {
  if (!clientToolNames.has(call.name) || emitted.has(call.id)) return;
  let input: object;
  try {
    const parsed: unknown = call.argsText ? JSON.parse(call.argsText) : {};
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
      throw new Error("Tool arguments must be a JSON object.");
    }
    input = parsed as object;
  } catch (error) {
    progress.report(new vscode.LanguageModelTextPart(`\n\nFleet returned invalid arguments for tool ${call.name}: ${error}`));
    emitted.add(call.id);
    return;
  }
  progress.report(new vscode.LanguageModelToolCallPart(call.id, call.name, input));
  emitted.add(call.id);
}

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

    const messages: FleetMessage[] = requestMessages.flatMap((message) => {
      const content = languageModelMessageText(message);
      if (!content.trim()) return [];
      return [{
        id: randomUUID(),
        role: message.role === vscode.LanguageModelChatMessageRole.Assistant ? "assistant" : "user",
        content,
      }];
    });
    if (options.toolMode === vscode.LanguageModelChatToolMode.Required) {
      messages.unshift({
        id: randomUUID(),
        role: "system",
        content: "The caller requires a tool call. Before giving a final answer, call one of the tools listed in this request.",
      });
    }

    // Durable context for the model picker: a link set with "Continue a fleet chat" (explicit), or the
    // opt-in carrier (agentFleet.contextCarrier: the id rides in an invisible data part, which must be
    // verified per VS Code build). Without either the call is not journaled (a thread id that is not a
    // hyphenated GUID opts out), so title-generation and other side requests never create contexts.
    const carrierEnabled = vscode.workspace.getConfiguration("agentFleet").get<boolean>("contextCarrier", false);
    const routing = routePickerRequest({
      carrierEnabled,
      carriedId: carrierEnabled ? contextIdFromRequestMessages(requestMessages) : null,
      linkedId: modelPickerLink()?.id ?? null,
      newId: randomUUID,
    });
    if (routing.journalOnly) {
      for (const message of messages) message.id = pickerMessageId(message.role, message.content);
    } else if (routing.contextId) {
      stableMessageIds(routing.contextId, messages);
    }

    const controller = new AbortController();
    const cancellation = token.onCancellationRequested(() => controller.abort());
    const stopApprovals = watchChatApprovals(routing.threadId, token);
    try {
      const response = await fetch(backendUrl(), {
        method: "POST",
        headers: { "content-type": "application/json" },
        signal: controller.signal,
        body: JSON.stringify({
          threadId: routing.threadId,
          runId: randomUUID(),
          tools: tools.map(toAGUITool),
          context: workspaceContext(backendUrl(), vscode.workspace.workspaceFolders?.map((folder) => folder.uri) ?? []),
          // "journal": this chat joined a conversation; record it without replacing that conversation's
          // transcript with VS Code's (the backend hands the model the conversation's latest turns instead).
          forwardedProps: routing.journalOnly ? { fleetSurface: "vscode-model", fleetTranscript: "journal" } : { fleetSurface: "vscode-model" },
          state: {},
          messages,
        }),
      });

      if (!response.ok || !response.body) {
        const details = (await response.text().catch(() => "")).trim();
        throw new Error(`Fleet backend returned HTTP ${response.status}${details ? `: ${clip(details, 1200)}` : "."}`);
      }

      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let buffer = "";
      const calls = new Map<string, ToolCallState>();
      const emitted = new Set<string>();
      const clientToolNames = new Set(tools.map((tool) => tool.name));

      const consumeLine = (line: string) => {
        if (!line.startsWith("data:")) return;
        const payload = line.slice(5).trim();
        if (!payload || payload === "[DONE]") return;

        let event: Record<string, unknown>;
        try {
          event = JSON.parse(payload);
        } catch {
          return;
        }

        switch (event.type) {
          case "TEXT_MESSAGE_CONTENT":
            if (typeof event.delta === "string") progress.report(new vscode.LanguageModelTextPart(event.delta));
            break;
          case "TOOL_CALL_START": {
            const id = typeof event.toolCallId === "string" ? event.toolCallId : randomUUID();
            const name = typeof event.toolCallName === "string" ? event.toolCallName : "";
            calls.set(id, { id, name, argsText: "" });
            break;
          }
          case "TOOL_CALL_ARGS":
            if (typeof event.toolCallId === "string" && typeof event.delta === "string") {
              const call = calls.get(event.toolCallId);
              if (call) call.argsText += event.delta;
            }
            break;
          case "TOOL_CALL_END":
            if (typeof event.toolCallId === "string") {
              const call = calls.get(event.toolCallId);
              if (call) flushLanguageModelToolCall(call, clientToolNames, progress, emitted);
            }
            break;
          case "TOOL_CALL_RESULT": {
            const id = typeof event.toolCallId === "string" ? event.toolCallId : "";
            const call = calls.get(id);
            if (call?.name === "propose_plan") {
              const result = toolResultText(event.content);
              const markdownStart = result.indexOf("\n# ");
              const plan = (markdownStart >= 0 ? result.slice(markdownStart + 1) : result).replace(PLAN_MARKER, "").trim();
              if (plan) progress.report(new vscode.LanguageModelTextPart(`\n\n---\n\n${plan}\n\n`));
            }
            break;
          }
          case "RUN_ERROR":
            throw new Error(`Fleet backend error: ${JSON.stringify(event.message ?? event)}`);
          default:
            break;
        }
      };

      try {
        while (true) {
          if (token.isCancellationRequested) {
            await reader.cancel();
            return;
          }
          const { done, value } = await reader.read();
          if (done) break;
          buffer += decoder.decode(value, { stream: true });
          const lines = buffer.split("\n");
          buffer = lines.pop() ?? "";
          for (const line of lines) consumeLine(line.trimEnd());
        }
        buffer += decoder.decode();
        if (buffer) consumeLine(buffer.trimEnd());
        // Some AG-UI implementations omit TOOL_CALL_END on the final client-tool event.
        for (const call of calls.values()) flushLanguageModelToolCall(call, clientToolNames, progress, emitted);
        if (routing.carrierId) {
          progress.report(vscode.LanguageModelDataPart.json({ fleetContextId: routing.carrierId }, CONTEXT_MIME));
        }
      } finally {
        reader.releaseLock();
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

