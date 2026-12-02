import * as vscode from "vscode";
import { webBase } from "./backend";
import { parkedNotice } from "./planNotices";
import { PLAN_STATUS, type PlanSummaryWire, fetchPlanList, planReport, showPlanStatus, statusWords } from "./planApi";
import { clip, errorText } from "./text";

// Watches the plans the fleet is running: a progress notification while one runs, a warning when a step is parked,
// and one message when it is blocked, done or rejected. Watches are remembered in the extension's global state so a
// restart of VS Code picks them up again. The live view opens beside the code.

/**
 * Opens the live view beside the code, in VS Code's Simple Browser, or in the system browser when that is turned off.
 * It shows the page of one plan, or of a conversation's plan (being worked out, then the plan), or what the fleet is doing.
 */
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

// The statuses that end a watch with one message. A blocked plan stops and needs the user; the others are finished.
const WATCH_ENDS_STATUSES: readonly string[] = [PLAN_STATUS.blocked, PLAN_STATUS.done, PLAN_STATUS.rejected];

let planWatchState: vscode.Memento | undefined;

type Progress = vscode.Progress<{ message?: string; increment?: number }>;

const pause = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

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

// Starts watching one plan: a progress notification until the plan is finished, and the watch is forgotten afterwards.
function monitorPlan(planId: string): void {
  if (monitoredPlans.has(planId)) return;
  monitoredPlans.add(planId);

  void vscode.window.withProgress(
    { location: vscode.ProgressLocation.Notification, title: "Agent Fleet is working", cancellable: false },
    (progress) => followUntilFinished(planId, progress),
  );
}

async function followUntilFinished(planId: string, progress: Progress): Promise<void> {
  try {
    await watchUntilFinished(planId, progress);
  } catch (error) {
    void vscode.window.showErrorMessage(`Could not monitor Agent Fleet plan: ${clip(errorText(error), 300)}`);
  } finally {
    stopMonitoring(planId);
  }
}

// Polls the plan every few seconds: progress and parked steps as they change, and one message when it ends.
async function watchUntilFinished(planId: string, progress: Progress): Promise<void> {
  let told = parkedTold(planId);
  while (true) {
    const plan = await fetchPlanWhenReachable(planId, progress);
    if (!plan) {
      void vscode.window.showErrorMessage(`Agent Fleet no longer has plan ${planId}.`);
      return;
    }

    progress.report({ message: progressMessage(plan) });
    told = announceParkedSteps(planId, told, plan);

    if (!WATCH_ENDS_STATUSES.includes(plan.status)) {
      await pause(2500);
      continue;
    }
    await announceOutcome(planId, plan);
    return;
  }
}

// The plan from the backend's list, or undefined when the list does not contain it. While the backend cannot be reached,
// the progress shows that and the watch tries again.
async function fetchPlanWhenReachable(planId: string, progress: Progress): Promise<PlanSummaryWire | undefined> {
  while (true) {
    try {
      const plans = await fetchPlanList();
      return plans.find((candidate) => candidate.id === planId);
    } catch (error) {
      progress.report({ message: `Reconnecting to Agent Fleet: ${clip(errorText(error), 160)}` });
      await pause(5000);
    }
  }
}

function progressMessage(plan: PlanSummaryWire): string {
  return `${plan.title}: ${statusWords(plan.status)} · ${plan.stepsDone}/${plan.stepsTotal} steps${plan.stepsParked ? ` · ${plan.stepsParked} parked` : ""}`;
}

// A step that gets stuck is parked and the plan goes on: that is one message of its own, shown without holding up the
// watch. Returns how many parked steps the user has now been told about.
function announceParkedSteps(planId: string, told: number, plan: PlanSummaryWire): number {
  const parked = parkedNotice(told, plan);
  if (parked.announced !== told) rememberParkedTold(planId, parked.announced);
  if (parked.text && plan.status !== PLAN_STATUS.blocked) {
    void vscode.window.showWarningMessage(parked.text, "Open report", "Watch it live").then((choice) => followUpOn(choice, planId));
  }
  return parked.announced;
}

// The one message that ends a watch: an error with the reason when the plan is blocked, else done or rejected.
async function announceOutcome(planId: string, plan: PlanSummaryWire): Promise<void> {
  if (plan.status === PLAN_STATUS.blocked) {
    const message = blockedMessage(plan, await blockedReason(planId));
    await followUpOn(await vscode.window.showErrorMessage(message, "Open report", "Watch it live"), planId);
    return;
  }
  const message = plan.status === PLAN_STATUS.done
    ? `Agent Fleet finished "${plan.title}" (${plan.stepsDone}/${plan.stepsTotal} steps).`
    : `Agent Fleet rejected "${plan.title}".`;
  await followUpOn(await vscode.window.showInformationMessage(message, "Open report", "Watch it live"), planId);
}

function blockedMessage(plan: PlanSummaryWire, reason: string | undefined): string {
  const parked = plan.stepsParked ? ` (${plan.stepsParked} parked)` : "";
  return `Agent Fleet blocked "${plan.title}" at ${plan.stepsDone}/${plan.stepsTotal} steps${parked}${reason ? `: ${clip(reason, 180)}` : "."}`;
}

// What the report says about where the plan stopped, as one line of plain text. Undefined when the report has no such
// section.
async function blockedReason(planId: string): Promise<string | undefined> {
  let section: string | undefined;
  try {
    section = (await planReport(planId)).report.match(/## Where it stopped\s*([\s\S]*?)(?=\n## |$)/)?.[1];
  } catch (error) {
    section = `Could not load the full report: ${errorText(error)}`;
  }
  return section?.replace(/[\r\n`*_#]/g, " ").replace(/\s+/g, " ").trim();
}

// The buttons of a notice: the report, or the live view.
async function followUpOn(choice: string | undefined, planId: string): Promise<void> {
  if (choice === "Open report") await showPlanStatus(planId);
  if (choice === "Watch it live") await watchPlanLive(planId);
}

// The end of a watch, however it ended: the plan is not monitored any more, and it is dropped from the list kept for a restart.
function stopMonitoring(planId: string): void {
  rememberParkedTold(planId, 0);
  monitoredPlans.delete(planId);
  if (planWatchState) {
    void planWatchState.update(
      PLAN_WATCHES_KEY,
      planWatchState.get<string[]>(PLAN_WATCHES_KEY, []).filter((id) => id !== planId),
    ).then(undefined, () => undefined);
  }
}

/**
 * Starts following a plan that was just submitted: it is remembered in the global state so a restart of VS Code picks
 * it up again, a progress notification tracks it, and its live view opens beside the code.
 */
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

/** Called once from activate(): the watches saved by an earlier session start again. */
export function resumePlanWatches(globalState: vscode.Memento): void {
  planWatchState = globalState;
  for (const planId of planWatchState.get<string[]>(PLAN_WATCHES_KEY, [])) monitorPlan(planId);
}
