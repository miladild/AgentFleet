import * as vscode from "vscode";
import { backendFetch, plansUrl, webBase } from "./backend";
import { parkedNotice } from "./planNotices";
import { type PlanSummaryWire, planReport, showPlanStatus } from "./planApi";
import { clip, errorText } from "./text";

// Watches the plans the fleet is running: a progress notification while one runs, a warning when a step is parked,
// and one message when it is blocked, done or rejected. Watches are remembered in the extension's global state so a
// restart of VS Code picks them up again. The live view opens beside the code.

// The live view in VS Code's own Simple Browser, beside the code; the system browser if that is turned off. A plan's
// own page, a conversation's (its plan being worked out, then the plan), or whatever the fleet is doing.
export async function watchPlanLive(planId?: string, contextId?: string): Promise<void> {
  const url = `${webBase()}/live${planId ? `/${planId}` : contextId ? `?context=${encodeURIComponent(contextId)}` : ""}`;
  try {
    await vscode.commands.executeCommand("simpleBrowser.show", url);
  } catch {
    await vscode.env.openExternal(vscode.Uri.parse(url));
  }
}

const monitoredPlans = new Set<string>();

const PLAN_WATCHES_KEY = "agentFleet.planWatches";

// How many parked steps of each plan the user was already told about, so a reload of VS Code does not tell them again.
const PARKED_TOLD_KEY = "agentFleet.parkedTold";

let planWatchState: vscode.Memento | undefined;

function parkedTold(planId: string): number {
  return planWatchState?.get<Record<string, number>>(PARKED_TOLD_KEY, {})[planId] ?? 0;
}

function rememberParkedTold(planId: string, count: number): void {
  if (!planWatchState) return;
  const told = { ...planWatchState.get<Record<string, number>>(PARKED_TOLD_KEY, {}) };
  if (count > 0) told[planId] = count;
  else delete told[planId];
  void planWatchState.update(PARKED_TOLD_KEY, told).then(undefined, () => undefined);
}

function monitorPlan(planId: string): void {
  if (monitoredPlans.has(planId)) return;
  monitoredPlans.add(planId);

  void vscode.window.withProgress(
    { location: vscode.ProgressLocation.Notification, title: "Agent Fleet is working", cancellable: false },
    async (progress) => {
      let told = parkedTold(planId);
      try {
        while (true) {
          let plan: PlanSummaryWire | undefined;
          try {
            const response = await backendFetch(plansUrl());
            if (!response.ok) throw new Error(`Fleet backend returned HTTP ${response.status}.`);
            const plans = (await response.json()) as PlanSummaryWire[];
            plan = plans.find((candidate) => candidate.id === planId);
          } catch (error) {
            progress.report({ message: `Reconnecting to Agent Fleet: ${clip(errorText(error), 160)}` });
            await new Promise((resolve) => setTimeout(resolve, 5000));
            continue;
          }

          if (!plan) {
            void vscode.window.showErrorMessage(`Agent Fleet no longer has plan ${planId}.`);
            return;
          }

          progress.report({
            message: `${plan.title}: ${plan.status.replace(/-/g, " ")} · ${plan.stepsDone}/${plan.stepsTotal} steps${plan.stepsParked ? ` · ${plan.stepsParked} parked` : ""}`,
          });

          // A step that gets stuck is parked and the plan goes on: that is one message of its own, shown without holding up the watch.
          const parked = parkedNotice(told, plan);
          if (parked.announced !== told) rememberParkedTold(planId, parked.announced);
          told = parked.announced;
          if (parked.text && plan.status !== "blocked") {
            void vscode.window.showWarningMessage(parked.text, "Open report", "Watch it live").then(async (choice) => {
              if (choice === "Open report") await showPlanStatus(planId);
              if (choice === "Watch it live") await watchPlanLive(planId);
            });
          }

          if (!["blocked", "done", "rejected"].includes(plan.status)) {
            await new Promise((resolve) => setTimeout(resolve, 2500));
            continue;
          }

          let blockedSection: string | undefined;
          if (plan.status === "blocked") {
            try {
              blockedSection = (await planReport(planId)).report.match(/## Where it stopped\s*([\s\S]*?)(?=\n## |$)/)?.[1];
            } catch (error) {
              blockedSection = `Could not load the full report: ${errorText(error)}`;
            }
          }
          const blockedReason = blockedSection?.replace(/[\r\n`*_#]/g, " ").replace(/\s+/g, " ").trim();
          const message = plan.status === "blocked"
            ? `Agent Fleet blocked "${plan.title}" at ${plan.stepsDone}/${plan.stepsTotal} steps${plan.stepsParked ? ` (${plan.stepsParked} parked)` : ""}${blockedReason ? `: ${clip(blockedReason, 180)}` : "."}`
            : plan.status === "done"
              ? `Agent Fleet finished "${plan.title}" (${plan.stepsDone}/${plan.stepsTotal} steps).`
              : `Agent Fleet rejected "${plan.title}".`;
          const choice = plan.status === "blocked"
            ? await vscode.window.showErrorMessage(message, "Open report", "Watch it live")
            : await vscode.window.showInformationMessage(message, "Open report", "Watch it live");
          if (choice === "Open report") await showPlanStatus(planId);
          if (choice === "Watch it live") await watchPlanLive(planId);
          return;
        }
      } catch (error) {
        void vscode.window.showErrorMessage(`Could not monitor Agent Fleet plan: ${clip(errorText(error), 300)}`);
      } finally {
        rememberParkedTold(planId, 0);
        monitoredPlans.delete(planId);
        if (planWatchState) {
          void planWatchState.update(
            PLAN_WATCHES_KEY,
            planWatchState.get<string[]>(PLAN_WATCHES_KEY, []).filter((id) => id !== planId),
          ).then(undefined, () => undefined);
        }
      }
    },
  );
}

export async function followPlan(planId: string): Promise<void> {
  if (planWatchState) {
    const ids = planWatchState.get<string[]>(PLAN_WATCHES_KEY, []);
    try {
      await planWatchState.update(PLAN_WATCHES_KEY, [...new Set([...ids, planId])]);
    } catch {
      // Keep this run visible even if VS Code cannot persist the restart recovery hint.
    }
  }
  monitorPlan(planId);
  void watchPlanLive(planId);
}

// Called once from activate(): the watches saved by an earlier session start again.
export function resumePlanWatches(globalState: vscode.Memento): void {
  planWatchState = globalState;
  for (const planId of planWatchState.get<string[]>(PLAN_WATCHES_KEY, [])) monitorPlan(planId);
}
