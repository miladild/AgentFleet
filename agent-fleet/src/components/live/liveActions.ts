import { useState } from "react";
import { type PlanStep } from "../plan/PlanCard";
import { sendJson } from "../shared/apiClient";

/** approve, reject, stop, retry or skip a step, with the confirmation each needs; true while one is on its way. */
export function usePlanAction(planId: string) {
  const [acting, setActing] = useState(false);
  async function act(action: "stop" | "approve" | "reject" | "skip" | "retry", step?: PlanStep) {
    const question =
      action === "stop"
        ? "Stop this plan? Finished steps stay done; you can resume it later."
        : action === "reject"
          ? "Reject this plan? It will not run."
          : action === "skip" && step
            ? `Skip step ${step.id} (${step.title})? It counts as done without its check, and the plan goes on with the next step.`
            : null;
    if (question && !window.confirm(question)) return;
    setActing(true);
    try {
      const query = action === "skip" && step ? `?step=${step.id}&resume=true` : action === "retry" && step ? `?step=${step.id}` : "";
      const res = await sendJson(`/api/plans/${planId}/${action}${query}`, "POST");
      if (!res.ok) {
        const body = await res.json().catch(() => ({}));
        window.alert(body.error ?? `Could not ${action} the plan.`);
      }
    } finally {
      setActing(false);
    }
  }
  return [acting, act] as const;
}
