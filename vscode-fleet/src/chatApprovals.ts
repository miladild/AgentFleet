import * as vscode from "vscode";
import { approvalText,isHyphenatedGuid,watchApprovals } from "./approvalPrompts";
import { approvalsUrl } from "./backend";

/**
 * Watches for tool calls the backend holds for an answer (the chatApprovals setting) and answers them here as well as in
 * the web UI, because a chat started from VS Code has no card there. Only this chat's calls are shown (see
 * includeUnattributed). The returned function ends the watch; the watch also ends by itself when the request is cancelled.
 */
export function watchChatApprovals(threadId: string, token: vscode.CancellationToken): () => void {
  const controller = new AbortController();
  const cancellation = token.onCancellationRequested(() => controller.abort());
  void watchApprovals({
    threadId,
    signal: controller.signal,
    // Only a hyphenated GUID thread id gets a durable context on the backend. Other chats (the model picker's default
    // mode) have their calls labelled with no chat id, so for them those calls are shown too.
    includeUnattributed: !isHyphenatedGuid(threadId),
    list: async () => {
      const response = await fetch(approvalsUrl(), { signal: controller.signal });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      return response.json();
    },
    decide: async (id, approve) => {
      const response = await fetch(`${approvalsUrl()}/${encodeURIComponent(id)}/${approve ? "approve" : "reject"}`, {
        method: "POST",
      });
      // 404: the call was already answered or timed out, so there is nothing left to decide.
      if (!response.ok && response.status !== 404) throw new Error(`HTTP ${response.status}`);
    },
    ask: async (item) => {
      const { message } = approvalText(item);
      const choice = await vscode.window.showWarningMessage(message, "Allow", "Refuse");
      if (choice === "Allow") return "approve";
      if (choice === "Refuse") return "reject";
      return undefined;
    },
  });
  return () => {
    controller.abort();
    cancellation.dispose();
  };
}
