"use client";

import { useState } from "react";
import { useAgent } from "@copilotkit/react-core/v2";
import { PlanActionButtons } from "./PlanActionButtons";
import { PlanBody } from "./PlanBody";
import { PlanChoiceSelects } from "./PlanChoiceSelects";
import { PlanHeader } from "./PlanHeader";
import { approvalBody, approvedNote, type ApprovalChoices } from "./planApprovalModel";
import { usePlanActions } from "./usePlanActions";
import { usePlan } from "./usePlan";

export type { Plan, PlanRunEvent, PlanStep } from "./planModel";
export { waitingOn } from "./planModel";

/** A plan as the user sees it: goal, assumptions, diagram, and steps with live status, plus
 * the approve and reject buttons that unlock the agent's write tools. */
export function PlanCard({ planId }: { planId: string }) {
  const { plan, error, refresh } = usePlan(planId);
  const { agent } = useAgent();
  const { busy, actionError, approve, stop, reject } = usePlanActions(planId, refresh);
  const [exportToProject, setExportToProject] = useState(false);
  const [recoveryChoice, setRecoveryChoice] = useState<string | null>(null);
  const [healChoice, setHealChoice] = useState<string | null>(null);
  const [retryChoice, setRetryChoice] = useState<number | null>(null);
  const [reviewChoice, setReviewChoice] = useState<string | null>(null);
  const choices: ApprovalChoices = { exportToProject, recoveryChoice, healChoice, retryChoice, reviewChoice };

  if (!plan) {
    return (
      <div className="my-2 rounded-md border border-neutral-800 bg-neutral-950 px-3 py-2 text-xs text-neutral-500">
        {error ?? "Loading plan..."}
      </div>
    );
  }

  const canApprove = plan.status === "awaiting-approval" || plan.status === "blocked";
  const canStop = plan.status === "approved" || plan.status === "running";

  return (
    <div className="my-2 rounded-md border border-neutral-700 bg-neutral-950 overflow-hidden text-sm">
      <PlanHeader plan={plan} />
      <PlanBody plan={plan} />

      {(canApprove || canStop) && (
        <div className="px-3 py-2 border-t border-neutral-800 flex flex-wrap items-center gap-2">
          <PlanChoiceSelects plan={plan} canApprove={canApprove} busy={busy} recoveryChoice={recoveryChoice} setRecoveryChoice={setRecoveryChoice} healChoice={healChoice} setHealChoice={setHealChoice} retryChoice={retryChoice} setRetryChoice={setRetryChoice} reviewChoice={reviewChoice} setReviewChoice={setReviewChoice} />
          <PlanActionButtons
            plan={plan}
            canApprove={canApprove}
            canStop={canStop}
            busy={busy}
            exportToProject={exportToProject}
            setExportToProject={setExportToProject}
            actionError={actionError}
            approve={() =>
              approve(approvalBody(choices, plan), (approved) =>
                agent.addMessage({ id: crypto.randomUUID(), role: "assistant", content: approvedNote(planId, approved) }),
              )
            }
            stop={stop}
            reject={reject}
          />
        </div>
      )}
    </div>
  );
}
