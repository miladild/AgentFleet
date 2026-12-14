import { MermaidDiagram } from "./MermaidDiagram";
import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import { PlanSteps } from "./PlanSteps";
import { RequirementsSection, Section } from "./PlanSections";
import { RunLog } from "./RunLog";
import type { Plan } from "@/wire/plan";
import { formatDateTime } from "@/components/shared/textFormat";

/** The goal, the lists, the diagram, the steps and the run log of a plan. */
export function PlanBody({ plan }: { plan: Plan }) {
  const done = plan.steps.filter((s) => s.status === "done").length;
  return (
    <div className="plan-body">
      {plan.goal && <p className="plan-goal">{plan.goal}</p>}
      {plan.status === "done" && planEvidenceLabel(plan.evidence) && (
        <span className={`plan-evidence ${planEvidenceClass(plan.evidence)}`}>{planEvidenceLabel(plan.evidence)}</span>
      )}
      {plan.runDeadlineUtc && <p className="plan-note">Run deadline: {formatDateTime(plan.runDeadlineUtc)}</p>}

      <div className="plan-lists">
        <Section title="Open questions" items={plan.openQuestions} defaultOpen />
        <Section title="Assumptions" items={plan.assumptions} />
        <RequirementsSection requirements={plan.requirements} />
        <Section title="Risks" items={plan.risks} />
      </div>

      {plan.diagram && <MermaidDiagram code={plan.diagram} />}
      {plan.diagramNote && <p className="plan-note">{plan.diagramNote}</p>}

      <PlanSteps plan={plan} done={done} />

      {plan.events && plan.events.length > 0 && <RunLog planId={plan.id} events={plan.events} />}

      {plan.contextId && (
        <div className="plan-link-row">
          <button
            type="button"
            onClick={() => window.dispatchEvent(new CustomEvent("fleet:open-context", { detail: plan.contextId }))}
            title="Decisions, handoffs, files and what each step was given"
            className="plan-link"
          >
            Open this plan's durable context
          </button>
        </div>
      )}
    </div>
  );
}
