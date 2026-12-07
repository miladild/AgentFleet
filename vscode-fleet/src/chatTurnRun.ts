import type * as vscode from "vscode";
import type { WireMessage } from "./fleetLink";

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
