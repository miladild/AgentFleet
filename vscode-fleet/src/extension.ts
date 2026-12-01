import * as vscode from "vscode";
import { registerChatContinuation } from "./chatContinuation";
import { PLAN_STATUS_TOOL, RUN_PLAN_TOOL, fleetChatHandler } from "./chatParticipant";
import { FleetLanguageModelProvider } from "./languageModelProvider";
import { planAction, showPlanStatus } from "./planApi";
import { PlanStatusTool, RunPlanTool } from "./planTools";
import { followPlan, resumePlanWatches, watchPlanLive } from "./planWatch";

export function activate(context: vscode.ExtensionContext) {
  resumePlanWatches(context.globalState);
  context.subscriptions.push(vscode.lm.registerLanguageModelChatProvider("agent-fleet", new FleetLanguageModelProvider()));
  const participant = vscode.chat.createChatParticipant("agent-fleet.fleet", fleetChatHandler);
  context.subscriptions.push(
    participant,
    vscode.lm.registerTool(RUN_PLAN_TOOL, new RunPlanTool()),
    vscode.lm.registerTool(PLAN_STATUS_TOOL, new PlanStatusTool()),
  );

  registerChatContinuation(context);
  registerPlanCommands(context);
}

// The buttons under a proposed plan. Approving starts the backend's plan runner, which carries the plan out in the
// background; there is nothing for the chat to resume, so the confirmation offers a live status view instead.
function registerPlanCommands(context: vscode.ExtensionContext): void {
  context.subscriptions.push(
    vscode.commands.registerCommand("agentFleet.approvePlan", approvePlan),
    vscode.commands.registerCommand("agentFleet.watchPlan", (planId?: string | null, contextId?: string) =>
      watchPlanLive(typeof planId === "string" ? planId : undefined, typeof contextId === "string" ? contextId : undefined),
    ),
    vscode.commands.registerCommand("agentFleet.rejectPlan", async (planId: string) => {
      const res = await planAction(planId, "reject");
      if (res?.ok) void vscode.window.showInformationMessage("Plan rejected. Nothing was changed.");
    }),
    vscode.commands.registerCommand("agentFleet.stopPlan", async (planId: string) => {
      const res = await planAction(planId, "stop");
      if (res?.ok) void vscode.window.showInformationMessage("Plan stopped.");
    }),
    vscode.commands.registerCommand("agentFleet.showPlan", (planId: string) => showPlanStatus(planId)),
  );
}

async function approvePlan(planId: string): Promise<void> {
  const res = await planAction(planId, "approve");
  if (!res) return;
  if (!res.ok) {
    const body = (await res.json().catch(() => ({}))) as { error?: string };
    void vscode.window.showErrorMessage(body.error ?? "Could not approve the plan.");
    return;
  }
  await followPlan(planId);
  const choice = await vscode.window.showInformationMessage(
    "Plan approved. Its live view is open, and VS Code will keep showing progress while it runs.",
    "Show status",
  );
  if (choice === "Show status") await showPlanStatus(planId);
}

export function deactivate() {}
