import * as vscode from "vscode";
import { LONG_TIMEOUT_MS,backendBase,backendFetch,plansUrl } from "./backend";

export const PLAN_MARKER = /\[plan:([0-9a-f]{32})\]/;

export async function planAction(planId: string, action: "approve" | "reject" | "stop"): Promise<Response | null> {
  try {
    return await backendFetch(`${plansUrl()}/${planId}/${action}`, { method: "POST" }, LONG_TIMEOUT_MS);
  } catch (error) {
    void vscode.window.showErrorMessage(`Could not reach the fleet backend at ${backendBase()}: ${error}`);
    return null;
  }
}

export interface PlanSummaryWire {
  id: string;
  title: string;
  status: string;
  stepsDone: number;
  stepsTotal: number;
  /** Steps that are stuck and set aside while the rest of the plan goes on (absent from an older backend). */
  stepsParked?: number;
  updatedUtc: string;
}

// The plan that matters now: one running, then one waiting to start, one waiting for approval, one blocked,
// and otherwise the most recent.
function pickPlan(plans: PlanSummaryWire[]): PlanSummaryWire | undefined {
  const rank = (status: string) => ["running", "approved", "awaiting-approval", "blocked"].indexOf(status);
  return [...plans].sort((a, b) => {
    const ra = rank(a.status) < 0 ? 99 : rank(a.status);
    const rb = rank(b.status) < 0 ? 99 : rank(b.status);
    return ra !== rb ? ra - rb : Date.parse(b.updatedUtc) - Date.parse(a.updatedUtc);
  })[0];
}

// "@fleet /status": the run report in the chat, with the buttons that fit the plan's state.
export async function showStatusInChat(stream: vscode.ChatResponseStream): Promise<void> {
  let found: Awaited<ReturnType<typeof planReport>>;
  try {
    found = await planReport();
  } catch (error) {
    stream.markdown(`Could not reach the fleet backend at ${backendBase()}: ${error}`);
    return;
  }

  const { plan, report, others } = found;
  if (!plan) {
    stream.markdown("There are no plans yet. Start one with `@fleet /plan` and what you want done, for example `@fleet /plan add input validation to the signup form`.");
    return;
  }

  stream.markdown(report + "\n\n");
  if (plan.status === "running" || plan.status === "approved") {
    stream.button({ command: "agentFleet.stopPlan", title: "Stop it", arguments: [plan.id] });
  } else if (plan.status === "blocked") {
    stream.button({ command: "agentFleet.approvePlan", title: "Approve and resume", arguments: [plan.id] });
  } else if (plan.status === "awaiting-approval") {
    stream.button({ command: "agentFleet.approvePlan", title: "Approve and run", arguments: [plan.id] });
    stream.button({ command: "agentFleet.rejectPlan", title: "Reject", arguments: [plan.id] });
  }
  if (plan.status !== "rejected") {
    stream.button({ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [plan.id] });
  }
  stream.button({ command: "agentFleet.showPlan", title: "Open the report", arguments: [plan.id] });

  if (others.length > 0) {
    stream.markdown(
      "\n\nAlso: " + others.map((other) => `${other.title} (${other.status.replace("-", " ")}, ${other.stepsDone} of ${other.stepsTotal} steps)`).join("; ") + ".",
    );
  }
}

// The run report: how far the plan got, per-step attempts, the timeline and the files changed.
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
    void vscode.window.showErrorMessage(`Could not reach the fleet backend at ${backendBase()}: ${error}`);
  }
}

// The run report of the plan that matters now (or of a given plan), as text.
export async function planReport(planId?: string): Promise<{ plan?: PlanSummaryWire; report: string; others: PlanSummaryWire[] }> {
  const res = await backendFetch(plansUrl());
  if (!res.ok) throw new Error(`Fleet backend returned HTTP ${res.status}.`);
  const plans = (await res.json()) as PlanSummaryWire[];
  const plan = planId ? plans.find((candidate) => candidate.id === planId.trim()) : pickPlan(plans);
  if (!plan) return { report: "There are no plans yet.", others: [] };
  const reportRes = await backendFetch(`${plansUrl()}/${plan.id}/report`, {}, LONG_TIMEOUT_MS);
  const report = reportRes.ok
    ? (await reportRes.text()).replace(new RegExp(PLAN_MARKER.source, "g"), "").trim()
    : `# ${plan.title}\n\nStatus: ${plan.status}.`;
  const others = plans.filter((other) => other.id !== plan.id && ["running", "approved", "awaiting-approval", "blocked"].includes(other.status));
  return { plan, report, others };
}
