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

const NO_AGENT_UPDATES: [] = [];

/** A plan as the user sees it: goal, assumptions, diagram, and steps with live status, plus
 * the approve and reject buttons that unlock the agent's write tools. The approve and reject bar sticks to the
 * bottom of the scrolling chat or plans sheet, so it stays in reach on a long plan. */
export function PlanCard({ planId }: { planId: string }) {
  const { plan, error, refresh } = usePlan(planId);
  // The agent is only used when Approve is clicked, so the card does not subscribe to its updates: otherwise every
  // plan card in the conversation would be redrawn on each streamed token of a reply.
  const { agent } = useAgent({ updates: NO_AGENT_UPDATES });
  const { busy, actionError, approve, stop, reject } = usePlanActions(planId, refresh);
  const [exportToProject, setExportToProject] = useState(false);
  const [recoveryChoice, setRecoveryChoice] = useState<string | null>(null);
  const [healChoice, setHealChoice] = useState<string | null>(null);
  const [retryChoice, setRetryChoice] = useState<number | null>(null);
  const [reviewChoice, setReviewChoice] = useState<string | null>(null);
  const choices: ApprovalChoices = { exportToProject, recoveryChoice, healChoice, retryChoice, reviewChoice };

  if (!plan) {
    return <div className="plan-card plan-card-note">{error ?? "Loading plan..."}</div>;
  }

  const canApprove = plan.status === "awaiting-approval" || plan.status === "blocked";
  const canStop = plan.status === "approved" || plan.status === "running";

  return (
    <article className="plan-card" aria-label={plan.title}>
      <PlanHeader plan={plan} />
      <PlanBody plan={plan} />

      <PlanChoiceSelects
        plan={plan}
        canApprove={canApprove}
        busy={busy}
        exportToProject={exportToProject}
        setExportToProject={setExportToProject}
        recoveryChoice={recoveryChoice}
        setRecoveryChoice={setRecoveryChoice}
        healChoice={healChoice}
        setHealChoice={setHealChoice}
        retryChoice={retryChoice}
        setRetryChoice={setRetryChoice}
        reviewChoice={reviewChoice}
        setReviewChoice={setReviewChoice}
      />

      {(canApprove || canStop) && (
        <div className="plan-foot">
          <PlanActionButtons
            plan={plan}
            canApprove={canApprove}
            canStop={canStop}
            busy={busy}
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
    </article>
  );
}
