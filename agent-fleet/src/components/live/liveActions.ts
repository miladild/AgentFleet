import { useState } from "react";
import type { PlanStep } from "@/wire/plan";
import { sendJson } from "../shared/apiClient";
import { refusalMessage } from "../plan/planActionError";
import { PLAN_ACTED_EVENT } from "./liveFeedPolicy";

export type PlanAction = "stop" | "approve" | "reject" | "skip" | "retry";

/** What a plan action needs from the page: a way to send it, ask the person, tell them it failed, and say it went through. */
export type PlanActionDeps = {
  send: (path: string) => Promise<Response>;
  confirm: (question: string) => boolean;
  alert: (message: string) => void;
  acted: () => void;
};

/** The question to confirm before an action, or null when it needs none. */
function questionFor(action: PlanAction, step?: PlanStep): string | null {
  if (action === "stop") return "Stop this plan? Finished steps stay done; you can resume it later.";
  if (action === "reject") return "Reject this plan? It will not run.";
  if (action === "skip" && step) {
    return `Skip step ${step.id} (${step.title})? It counts as done without its check, and the plan goes on with the next step.`;
  }
  return null;
}

/**
 * Sends one plan action after its confirmation. A refusal shows the backend's reason, and a request that could not be
 * sent at all (the web server is restarting) says so, rather than failing without a word. Returns true when it went through.
 */
export async function runPlanAction(planId: string, action: PlanAction, step: PlanStep | undefined, deps: PlanActionDeps): Promise<boolean> {
  const question = questionFor(action, step);
  if (question && !deps.confirm(question)) return false;
  const query = action === "skip" && step ? `?step=${step.id}&resume=true` : action === "retry" && step ? `?step=${step.id}` : "";
  let res: Response;
  try {
    res = await deps.send(`/api/plans/${planId}/${action}${query}`);
  } catch {
    deps.alert(`Could not ${action} the plan: the web server did not answer. Try again in a moment.`);
    return false;
  }
  if (!res.ok) {
    const body = await res.json().catch(() => ({}));
    deps.alert(refusalMessage(body, `Could not ${action} the plan.`));
    return false;
  }
  deps.acted();
  return true;
}

/** approve, reject, stop, retry or skip a step, with the confirmation each needs; true while one is on its way. */
export function usePlanAction(planId: string) {
  const [acting, setActing] = useState(false);
  async function act(action: PlanAction, step?: PlanStep) {
    setActing(true);
    try {
      await runPlanAction(planId, action, step, {
        send: (path) => sendJson(path, "POST"),
        confirm: (question) => window.confirm(question),
        alert: (message) => window.alert(message),
        // The plan's feed reads again at once, so the change shows without waiting for the next tick.
        acted: () => window.dispatchEvent(new Event(PLAN_ACTED_EVENT)),
      });
    } finally {
      setActing(false);
    }
  }
  return [acting, act] as const;
}
