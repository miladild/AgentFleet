"use client";

import { useState } from "react";
import { useAgent } from "@copilotkit/react-core/v2";
import { MermaidDiagram } from "./MermaidDiagram";
import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import { PlanActionButtons } from "./plan/PlanActionButtons";
import { PlanChoiceSelects } from "./plan/PlanChoiceSelects";
import { PlanSteps } from "./plan/PlanSteps";
import { RequirementsSection, Section } from "./plan/PlanSections";
import { RunLog } from "./plan/RunLog";
import type { Plan } from "./plan/planModel";
import { STATUS_LABEL } from "./plan/planPresentation";
import { usePlan } from "./plan/usePlan";

export type { Plan, PlanRunEvent, PlanStep } from "./plan/planModel";
export { waitingOn } from "./plan/planModel";

/** A plan as the user sees it: goal, assumptions, diagram, and steps with live status, plus
 * the approve and reject buttons that unlock the agent's write tools. */
export function PlanCard({ planId }: { planId: string }) {
  const { plan, error, refresh } = usePlan(planId);
  const { agent } = useAgent();
  const [busy, setBusy] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [exportToProject, setExportToProject] = useState(false);
  const [recoveryChoice, setRecoveryChoice] = useState<string | null>(null);
  const [healChoice, setHealChoice] = useState<string | null>(null);
  const [retryChoice, setRetryChoice] = useState<number | null>(null);
  const [reviewChoice, setReviewChoice] = useState<string | null>(null);

  async function approve() {
    setBusy(true);
    setActionError(null);
    try {
      const res = await fetch(`/api/plans/${planId}/approve`, {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({
          exportToProject,
          recoveryScope: recoveryChoice ?? plan?.recoveryScope ?? "allow-hub-rescue",
          healChecks: healChoice ?? plan?.healChecks ?? "auto",
          autoRetries: retryChoice ?? plan?.autoRetries ?? 2,
          review: reviewChoice ?? plan?.review ?? "off",
        }),
      });
      if (!res.ok) {
        const data = await res.json().catch(() => ({}));
        setActionError(data.error ?? "Could not approve the plan.");
        return;
      }
      const approved = (await res.json().catch(() => null)) as Plan | null;
      await refresh();
      // Approving starts the plan runner on the backend. It carries the plan out in the background,
      // one verified step at a time, so there is no chat turn to resume: this card shows the progress.
      // The marker keeps a later question in this conversation tied to the plan.
      agent.addMessage({
        id: crypto.randomUUID(),
        role: "assistant",
        content: `Plan approved [plan:${planId}]. It is running in the background: each step is checked before the next one starts, and the plan card above shows how far it has got.${approved?.exportedPlanPath ? ` A Markdown copy is saved at ${approved.exportedPlanPath}.` : ""}`,
      });
    } catch {
      setActionError("Could not reach the backend.");
    } finally {
      setBusy(false);
    }
  }

  async function stop() {
    setBusy(true);
    setActionError(null);
    try {
      const res = await fetch(`/api/plans/${planId}/stop`, { method: "POST" });
      if (!res.ok) setActionError("Could not stop the plan.");
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  async function reject() {
    setBusy(true);
    setActionError(null);
    try {
      const res = await fetch(`/api/plans/${planId}/reject`, { method: "POST" });
      if (!res.ok) setActionError("Could not reject the plan.");
      await refresh();
    } finally {
      setBusy(false);
    }
  }

  if (!plan) {
    return (
      <div className="my-2 rounded-md border border-neutral-800 bg-neutral-950 px-3 py-2 text-xs text-neutral-500">
        {error ?? "Loading plan..."}
      </div>
    );
  }

  const status = STATUS_LABEL[plan.status] ?? { text: plan.status, className: "border-neutral-600 text-neutral-400" };
  const done = plan.steps.filter((s) => s.status === "done").length;
  const canApprove = plan.status === "awaiting-approval" || plan.status === "blocked";
  const canStop = plan.status === "approved" || plan.status === "running";

  return (
    <div className="my-2 rounded-md border border-neutral-700 bg-neutral-950 overflow-hidden text-sm">
      <div className="px-3 py-2 bg-neutral-900 flex items-start justify-between gap-3">
        <div className="min-w-0">
          <div className="font-medium text-neutral-100">{plan.title}</div>
          {plan.workingDirectory && (
            <div className="text-[11px] font-mono text-neutral-500 truncate">{plan.workingDirectory}</div>
          )}
        </div>
        <span className="shrink-0 flex items-center gap-2">
          {plan.status !== "rejected" && (
            <a
              href={`/live/${plan.id}`}
              target="_blank"
              rel="noreferrer"
              title="Watch it live in a page of its own: the plan, then its run"
              className="text-[11px] px-2 py-0.5 rounded-full border border-cyan-400/50 text-cyan-300 hover:bg-cyan-400/10"
            >
              ◉ Live
            </a>
          )}
          <span className={`text-[11px] px-2 py-0.5 rounded-full border ${status.className}`}>{status.text}</span>
        </span>
      </div>

      <div className="px-3 py-2 space-y-3">
        {plan.goal && <p className="text-xs text-neutral-300">{plan.goal}</p>}
        {plan.status === "done" && planEvidenceLabel(plan.evidence) && (
          <span className={`inline-flex rounded-full border px-2 py-0.5 text-[10px] ${planEvidenceClass(plan.evidence)}`}>
            {planEvidenceLabel(plan.evidence)}
          </span>
        )}
        {plan.runDeadlineUtc && (
          <p className="text-[11px] text-neutral-500">Run deadline: {new Date(plan.runDeadlineUtc).toLocaleString()}</p>
        )}
        <Section title="Open questions" items={plan.openQuestions} />
        <Section title="Assumptions" items={plan.assumptions} />
        <RequirementsSection requirements={plan.requirements} />
        <Section title="Risks" items={plan.risks} />

        {plan.diagram && <MermaidDiagram code={plan.diagram} />}
        {plan.diagramNote && <p className="text-[11px] text-neutral-500">{plan.diagramNote}</p>}

        <PlanSteps plan={plan} done={done} />

        {plan.events && plan.events.length > 0 && <RunLog planId={plan.id} events={plan.events} />}

        {plan.contextId && (
          <button
            type="button"
            onClick={() => window.dispatchEvent(new CustomEvent("fleet:open-context", { detail: plan.contextId }))}
            title="Decisions, handoffs, files and what each step was given"
            className="text-[11px] text-sky-400 hover:underline"
          >
            Open this plan's durable context
          </button>
        )}
      </div>

      {(canApprove || canStop) && (
        <div className="px-3 py-2 border-t border-neutral-800 flex flex-wrap items-center gap-2">
          <PlanChoiceSelects plan={plan} canApprove={canApprove} busy={busy} recoveryChoice={recoveryChoice} setRecoveryChoice={setRecoveryChoice} healChoice={healChoice} setHealChoice={setHealChoice} retryChoice={retryChoice} setRetryChoice={setRetryChoice} reviewChoice={reviewChoice} setReviewChoice={setReviewChoice} />
          <PlanActionButtons plan={plan} canApprove={canApprove} canStop={canStop} busy={busy} exportToProject={exportToProject} setExportToProject={setExportToProject} actionError={actionError} approve={approve} stop={stop} reject={reject} />
        </div>
      )}
    </div>
  );
}
