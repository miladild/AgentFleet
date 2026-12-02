import * as vscode from "vscode";
import { backendJson, sessionsUrl } from "./backend";
import { describeSession } from "./fleetLink";
import { isSessionSummary } from "./guards";
import { isContextId } from "./sessions";
import type { SessionSummary } from "./wire";

// Continuing a fleet chat from VS Code: the command that picks a conversation, the workspace link that the Fleet Router
// model keeps following, and the status bar item that shows which conversation is being continued.

// "Continue a fleet chat". The next new @fleet chat joins the picked conversation (held in memory, used
// once). The Fleet Router model keeps joining the linked one (saved for this workspace) until unlinked:
// the model picker has no per-chat identity VS Code is known to return, so the link is explicit.
const LINK_KEY = "agentFleet.modelPickerLink";

let pendingContinuation: { id: string; title: string } | undefined;

let workspaceState: vscode.Memento | undefined;

let statusItem: vscode.StatusBarItem | undefined;

/** The conversation the chat's model picker is linked to, or undefined when no valid link is stored. */
export function modelPickerLink(): { id: string; title: string } | undefined {
  const link = workspaceState?.get<{ id: string; title: string }>(LINK_KEY);
  return link && isContextId(link.id) ? link : undefined;
}

function refreshStatus(): void {
  if (!statusItem) return;
  const link = modelPickerLink();
  if (!link && !pendingContinuation) {
    statusItem.hide();
    return;
  }

  const short = (title: string) => (title.length > 28 ? `${title.slice(0, 28).trimEnd()}…` : title);
  statusItem.text = link ? `$(link) Fleet: ${short(link.title)}` : `$(comment-discussion) Fleet: ${short(pendingContinuation!.title)}`;
  const lines: string[] = [];
  if (link) lines.push(`Chats with the Fleet Router model continue "${link.title}".`);
  if (pendingContinuation) lines.push(`The next new @fleet chat continues "${pendingContinuation.title}".`);
  lines.push("Click to pick another fleet chat or remove the link.");
  statusItem.tooltip = lines.join("\n");
  statusItem.show();
}

async function unlinkModelPicker(): Promise<void> {
  const link = modelPickerLink();
  await workspaceState?.update(LINK_KEY, undefined);
  refreshStatus();
  if (link) void vscode.window.showInformationMessage(`The Fleet Router model no longer continues "${link.title}".`);
}

// "Continue a fleet chat": pick a saved chat (or the removal of the link), then say how it is continued.
async function continueChat(): Promise<void> {
  const sessions = await listFleetChats();
  if (!sessions) return;

  const items = chatPickerItems(sessions);
  if (items.length === 0) {
    void vscode.window.showInformationMessage("The fleet has no saved chats yet. Start one in the web UI or with @fleet.");
    return;
  }

  const picked = await vscode.window.showQuickPick(items, {
    title: "Continue a fleet chat",
    placeHolder: "A chat from the fleet's Sessions list (web UI or @fleet)",
    matchOnDescription: true,
  });
  if (!picked) return;
  if (picked.unlink || !picked.session) {
    await unlinkModelPicker();
    return;
  }
  await continueSession(picked.session);
}

// The fleet's saved chats that can be continued. Undefined after the failure has been shown.
async function listFleetChats(): Promise<SessionSummary[] | undefined> {
  try {
    const res = await backendJson(sessionsUrl());
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    if (!Array.isArray(res.data)) throw new Error("the list is not a list of chats");
    return res.data.filter(isSessionSummary).filter((session) => isContextId(session.id));
  } catch (error) {
    void vscode.window.showErrorMessage(`Could not list the fleet's chats at ${sessionsUrl()}: ${error}`);
    return undefined;
  }
}

type ChatItem = vscode.QuickPickItem & { session?: SessionSummary; unlink?: boolean };

// The picker's rows: the removal of the current link first (when there is one), then the chats.
function chatPickerItems(sessions: SessionSummary[]): ChatItem[] {
  const items: ChatItem[] = sessions.map((session) => ({
    label: session.title || "Untitled",
    description: describeSession(session.messageCount, session.updatedAtUtc),
    session,
  }));
  const link = modelPickerLink();
  if (link) items.unshift({ label: `$(debug-disconnect) Stop linking the Fleet Router model to "${link.title}"`, unlink: true });
  return items;
}

// Asks how the picked chat is continued, then does it.
async function continueSession(session: SessionSummary): Promise<void> {
  const title = session.title || "Untitled";
  const how = await vscode.window.showQuickPick(
    [
      { label: "In a new @fleet chat", detail: "The chat starts with this conversation's history and its record. Recommended.", value: "fleet" },
      {
        label: "With the Fleet Router model",
        detail: "Every Fleet Router chat in this workspace joins this conversation until you remove the link.",
        value: "model",
      },
    ],
    { title: `Continue "${title}"` },
  );
  if (!how) return;

  if (how.value === "fleet") {
    await continueInNewChat(session.id, title);
  } else {
    await linkModelPicker(session.id, title);
  }
}

// The next new @fleet chat joins the conversation. The new chat is opened here, or the user is told how to start it.
async function continueInNewChat(id: string, title: string): Promise<void> {
  pendingContinuation = { id, title };
  refreshStatus();
  try {
    await vscode.commands.executeCommand("workbench.action.chat.newChat");
    await vscode.commands.executeCommand("workbench.action.chat.open", { query: "@fleet ", isPartialQuery: true });
  } catch {
    void vscode.window.showInformationMessage(`Open a new chat and start your message with @fleet: it continues "${title}".`);
  }
}

// The Fleet Router model's chats join the conversation until the link is removed.
async function linkModelPicker(id: string, title: string): Promise<void> {
  await workspaceState?.update(LINK_KEY, { id, title });
  refreshStatus();
  void vscode.window.showInformationMessage(
    `Chats with Agent Fleet · Fleet Router now continue "${title}". Pick that model in the chat's model picker. The status bar item changes or removes the link.`,
  );
}

/** Takes the conversation picked for the next new @fleet chat. It is returned once and then cleared, so later calls get undefined. */
export function takePendingContinuation(): { id: string; title: string } | undefined {
  const pending = pendingContinuation;
  if (pending) {
    pendingContinuation = undefined;
    refreshStatus();
  }
  return pending;
}

/** Called once from activate(): sets up the status bar item, the continue and unlink commands, and the first status refresh. */
export function registerChatContinuation(context: vscode.ExtensionContext): void {
  workspaceState = context.workspaceState;
  statusItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 90);
  statusItem.command = "agentFleet.continueChat";
  context.subscriptions.push(
    statusItem,
    vscode.commands.registerCommand("agentFleet.continueChat", () => continueChat()),
    vscode.commands.registerCommand("agentFleet.unlinkModelPicker", () => unlinkModelPicker()),
  );
  refreshStatus();
}
