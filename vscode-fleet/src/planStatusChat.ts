import * as vscode from "vscode";
import { PLAN_STATUS, type PlanSummaryWire, planReport, statusWords, unreachableMessage } from "./planApi";

/** The buttons under a plan's status message in the chat, chosen by the plan's state. */
function planStatusButtons(stream: vscode.ChatResponseStream, plan: PlanSummaryWire): void {
  if (plan.status === PLAN_STATUS.running || plan.status === PLAN_STATUS.approved) {
    stream.button({ command: "agentFleet.stopPlan", title: "Stop it", arguments: [plan.id] });
  } else if (plan.status === PLAN_STATUS.blocked) {
    stream.button({ command: "agentFleet.approvePlan", title: "Approve and resume", arguments: [plan.id] });
  } else if (plan.status === PLAN_STATUS.awaitingApproval) {
    stream.button({ command: "agentFleet.approvePlan", title: "Approve and run", arguments: [plan.id] });
    stream.button({ command: "agentFleet.rejectPlan", title: "Reject", arguments: [plan.id] });
  }
  if (plan.status !== PLAN_STATUS.rejected) {
    stream.button({ command: "agentFleet.watchPlan", title: "Watch it live", arguments: [plan.id] });
  }
  stream.button({ command: "agentFleet.showPlan", title: "Open the report", arguments: [plan.id] });
}

/** Answers "@fleet /status": writes the run report of the plan that matters now into the chat, with its buttons and the other plans. */
export async function showStatusInChat(stream: vscode.ChatResponseStream): Promise<void> {
  let found: Awaited<ReturnType<typeof planReport>>;
  try {
    found = await planReport();
  } catch (error) {
    stream.markdown(unreachableMessage(error));
    return;
  }

  const { plan, report, others } = found;
  if (!plan) {
    stream.markdown("There are no plans yet. Start one with `@fleet /plan` and what you want done, for example `@fleet /plan add input validation to the signup form`.");
    return;
  }

  stream.markdown(report + "\n\n");
  planStatusButtons(stream, plan);

  if (others.length > 0) {
    stream.markdown(
      "\n\nAlso: " + others.map((other) => `${other.title} (${statusWords(other.status)}, ${other.stepsDone} of ${other.stepsTotal} steps)`).join("; ") + ".",
    );
  }
}
