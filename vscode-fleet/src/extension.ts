import * as vscode from "vscode";
import { registerChatContinuation } from "./chatContinuation";
import { PLAN_STATUS_TOOL, RUN_PLAN_TOOL, fleetChatHandler } from "./chatParticipant";
import { FleetLanguageModelProvider } from "./languageModelProvider";
import { planAction, showPlanStatus } from "./planApi";
import { refusalMessage } from "./planRefusal";
import { PlanStatusTool, RunPlanTool } from "./planTools";
import { followPlan, resumePlanWatches, watchPlanLive } from "./planWatch";

/**
 * Called by VS Code when the extension starts: registers the chat participant, the language model provider, the two plan
 * tools and the plan commands, and resumes the saved plan watches.
 */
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
      else if (res) await showRefusal(res, "Could not reject the plan.");
    }),
    vscode.commands.registerCommand("agentFleet.stopPlan", async (planId: string) => {
      const res = await planAction(planId, "stop");
      if (res?.ok) void vscode.window.showInformationMessage("Plan stopped.");
      else if (res) await showRefusal(res, "Could not stop the plan.");
    }),
    vscode.commands.registerCommand("agentFleet.showPlan", (planId: string) => showPlanStatus(planId)),
  );
}

async function approvePlan(planId: string): Promise<void> {
  const res = await planAction(planId, "approve");
  if (!res) return;
  if (!res.ok) {
    await showRefusal(res, "Could not approve the plan.");
    return;
  }
  await followPlan(planId);
  const choice = await vscode.window.showInformationMessage(
    "Plan approved. Its live view is open, and VS Code will keep showing progress while it runs.",
    "Show status",
  );
  if (choice === "Show status") await showPlanStatus(planId);
}

// Shows why the backend refused a plan action: its reason from the response body, or the fallback.
async function showRefusal(res: Response, fallback: string): Promise<void> {
  const body: unknown = await res.json().catch(() => null);
  void vscode.window.showErrorMessage(refusalMessage(body, fallback));
}

/** Called by VS Code when the extension stops. Nothing needs cleaning up: the subscriptions are disposed by VS Code. */
export function deactivate() {}
