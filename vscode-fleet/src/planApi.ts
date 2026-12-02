import * as vscode from "vscode";
import { LONG_TIMEOUT_MS, backendBase, backendFetch, backendJson, plansUrl } from "./backend";
import { isPlanSummary } from "./guards";
import type { PlanSummaryWire } from "./wire";

export type { PlanStatus, PlanSummaryWire } from "./wire";

/** Matches the marker line that propose_plan puts in its result; the first capture group is the plan id. */
export const PLAN_MARKER = /\[plan:([0-9a-f]{32})\]/;

/** The plan's markdown from the result of propose_plan: from its heading on, without the marker line. */
export function planMarkdown(resultText: string): string {
  const start = resultText.indexOf("\n# ");
  return (start >= 0 ? resultText.slice(start + 1) : resultText).replace(PLAN_MARKER, "").trim();
}

/** The plan statuses the backend reports, by the names the extension compares against. */
export const PLAN_STATUS = {
  awaitingApproval: "awaiting-approval",
  approved: "approved",
  running: "running",
  blocked: "blocked",
  done: "done",
  rejected: "rejected",
} as const;

// The plan states that still need the user or the fleet to act; the plan list shows them first.
const ACTIVE_STATUSES: readonly string[] = [PLAN_STATUS.running, PLAN_STATUS.approved, PLAN_STATUS.awaitingApproval, PLAN_STATUS.blocked];

/** A status as words for the chat: "awaiting-approval" reads "awaiting approval". */
export function statusWords(status: string): string {
  return status.replace(/-/g, " ");
}

/** The message shown when the backend cannot be reached, naming the address that was tried. */
export function unreachableMessage(error: unknown): string {
  return `Could not reach the fleet backend at ${backendBase()}: ${error}`;
}

/**
 * Sends an approve, reject or stop action for a plan to the backend. Returns the response (the caller checks its status),
 * or null after showing an error when the backend cannot be reached.
 */
export async function planAction(planId: string, action: "approve" | "reject" | "stop"): Promise<Response | null> {
  try {
    return await backendFetch(`${plansUrl()}/${planId}/${action}`, { method: "POST" }, LONG_TIMEOUT_MS);
  } catch (error) {
    void vscode.window.showErrorMessage(unreachableMessage(error));
    return null;
  }
}

/** Fetches the backend's plan list. Throws when the backend answers with an error or not with a list; a row that is not a plan is skipped. */
export async function fetchPlanList(): Promise<PlanSummaryWire[]> {
  const res = await backendJson(plansUrl());
  if (!res.ok) throw new Error(`Fleet backend returned HTTP ${res.status}.`);
  if (!Array.isArray(res.data)) throw new Error("Fleet backend did not return a plan list.");
  return res.data.filter(isPlanSummary);
}

// The plan that matters now: one running, then one waiting to start, one waiting for approval, one blocked,
// and otherwise the most recent.
function pickPlan(plans: PlanSummaryWire[]): PlanSummaryWire | undefined {
  const rank = (status: string) => ACTIVE_STATUSES.indexOf(status);
  return [...plans].sort((a, b) => {
    const ra = rank(a.status) < 0 ? 99 : rank(a.status);
    const rb = rank(b.status) < 0 ? 99 : rank(b.status);
    return ra !== rb ? ra - rb : Date.parse(b.updatedUtc) - Date.parse(a.updatedUtc);
  })[0];
}

/** Opens the run report of a plan in a document: how far the plan got, per-step attempts, the timeline and the files changed. */
export async function showPlanStatus(planId: string): Promise<void> {
  try {
    const res = await backendFetch(`${plansUrl()}/${planId}/report`, {}, LONG_TIMEOUT_MS);
    if (!res.ok) {
      void vscode.window.showErrorMessage("That plan no longer exists.");
      return;
    }
    const doc = await vscode.workspace.openTextDocument({ language: "markdown", content: await res.text() });
    await vscode.commands.executeCommand("markdown.showPreview", doc.uri);
  } catch (error) {
    void vscode.window.showErrorMessage(unreachableMessage(error));
  }
}

/**
 * The run report of the plan that matters now (or of a given plan), as text, with the other plans that are still active.
 * Without a usable report from the backend, the report is the plan's title and status.
 */
export async function planReport(planId?: string): Promise<{ plan?: PlanSummaryWire; report: string; others: PlanSummaryWire[] }> {
  const plans = await fetchPlanList();
  const plan = planId ? plans.find((candidate) => candidate.id === planId.trim()) : pickPlan(plans);
  if (!plan) return { report: "There are no plans yet.", others: [] };
  const reportRes = await backendFetch(`${plansUrl()}/${plan.id}/report`, {}, LONG_TIMEOUT_MS);
  const report = reportRes.ok
    ? (await reportRes.text()).replace(new RegExp(PLAN_MARKER.source, "g"), "").trim()
    : `# ${plan.title}\n\nStatus: ${plan.status}.`;
  const others = plans.filter((other) => other.id !== plan.id && ACTIVE_STATUSES.includes(other.status));
  return { plan, report, others };
}
