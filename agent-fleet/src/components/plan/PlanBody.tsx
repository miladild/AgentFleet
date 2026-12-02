import { MermaidDiagram } from "./MermaidDiagram";
import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import { PlanSteps } from "./PlanSteps";
import { RequirementsSection, Section } from "./PlanSections";
import { RunLog } from "./RunLog";
import type { Plan } from "./planModel";
import { formatDateTime } from "@/components/shared/textFormat";

/** The goal, the lists, the diagram, the steps and the run log of a plan. */
export function PlanBody({ plan }: { plan: Plan }) {
  const done = plan.steps.filter((s) => s.status === "done").length;
  return (
    <div className="px-3 py-2 space-y-3">
      {plan.goal && <p className="text-xs text-neutral-300">{plan.goal}</p>}
      {plan.status === "done" && planEvidenceLabel(plan.evidence) && (
        <span className={`inline-flex rounded-full border px-2 py-0.5 text-[10px] ${planEvidenceClass(plan.evidence)}`}>
          {planEvidenceLabel(plan.evidence)}
        </span>
      )}
      {plan.runDeadlineUtc && <p className="text-[11px] text-neutral-500">Run deadline: {formatDateTime(plan.runDeadlineUtc)}</p>}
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
  );
}
