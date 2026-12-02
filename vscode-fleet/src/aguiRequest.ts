import type * as vscode from "vscode";
import { type WireMessage } from "./fleetLink";

/**
 * Maps one VS Code tool to the shape the AG-UI endpoint reads. A tool with no schema gets an empty object schema, so
 * the backend always receives a parameters object.
 */
export function toAGUITool(tool: Pick<vscode.LanguageModelChatTool, "name" | "description" | "inputSchema">) {
  return {
    name: tool.name,
    description: tool.description,
    parameters: tool.inputSchema ?? { type: "object", properties: {} },
  };
}

/**
 * Builds the body of one AG-UI run request. The caller supplies its own run id, because the two chat paths create
 * theirs differently; the state is always empty.
 */
export function fleetRunRequest(run: {
  threadId: string;
  runId: string;
  tools: readonly Pick<vscode.LanguageModelChatTool, "name" | "description" | "inputSchema">[];
  context: readonly unknown[];
  forwardedProps: Record<string, unknown>;
  messages: readonly WireMessage[];
}) {
  return {
    threadId: run.threadId,
    runId: run.runId,
    tools: run.tools.map(toAGUITool),
    context: run.context,
    forwardedProps: run.forwardedProps,
    state: {},
    messages: run.messages,
  };
}
