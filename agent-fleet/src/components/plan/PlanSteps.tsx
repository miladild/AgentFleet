import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import type { Plan, PlanStep } from "@/wire/plan";
import { needsOtherThanChain, waitingOn } from "./planModel";
import { STEP_ICON } from "./planPresentation";

/** The numbered list of a plan's steps: the title and tier first, then the files and checks, then the flags and notes. */
export function PlanSteps({ plan, done }: { plan: Plan; done: number }) {
  return (
    <section className="plan-steps">
      <h4 className="ui-heading plan-steps-head">
        Steps ({done} of {plan.steps.length} done)
      </h4>
      <ol>
        {plan.steps.map((step) => (
          <StepItem key={step.id} plan={plan} step={step} />
        ))}
      </ol>
    </section>
  );
}

function StepItem({ plan, step }: { plan: Plan; step: PlanStep }) {
  const icon = STEP_ICON[step.status] ?? STEP_ICON.pending;
  const waiting = waitingOn(plan.steps, step);
  const retries = step.autoRetries != null ? (step.autoRetries === 0 ? "no auto retry" : `${step.autoRetries} auto retr${step.autoRetries === 1 ? "y" : "ies"}`) : null;
  const settings = [
    retries,
    step.rescue ? (step.rescue === "worker-only" ? "worker only" : "hub rescue") : null,
    step.review ? (step.review === "off" ? "no second opinion" : "second opinion") : null,
  ].filter(Boolean).join(" · ");

  return (
    <li className="plan-step">
      <span className={`plan-step-glyph ${icon.className}`} title={step.status}>
        {icon.glyph}
      </span>
      <div className="plan-step-body">
        <div className="plan-step-title">
          {step.id}. {step.title}
          {step.kind === "tests" && <span className="plan-tag plan-tag-tests">tests</span>}
          <span className="plan-tag">{step.tier}</span>
          {step.status === "done" && planEvidenceLabel(step.evidence) && (
            <span className={`plan-evidence plan-evidence-small ${planEvidenceClass(step.evidence)}`}>{planEvidenceLabel(step.evidence)}</span>
          )}
        </div>

        {step.detail && <div className="plan-step-detail">{step.detail}</div>}
        {step.files.length > 0 && <div className="plan-mono">{step.files.join(", ")}</div>}
        {step.verify && (
          <div className="plan-mono">
            {step.id === plan.steps[plan.steps.length - 1]?.id ? "runner final validation: " : "verify: "}
            {step.verify}
          </div>
        )}
        {step.originalVerify && (
          <div className="plan-mono plan-changed" title="The fleet changed this step's check because it could not run or finish. The original is kept here and in the run log.">
            check changed by the fleet, was: {step.originalVerify}
          </div>
        )}

        <div className="plan-flags">
          <span
            className={`plan-flag ${step.retrySafe ? "plan-flag-ok" : "plan-flag-warn"}`}
            title={step.retrySafe ? "This local step may resume automatically after a backend restart." : "If the backend restarts during this step, it will stop for review before retrying."}
          >
            {step.retrySafe ? "restart-safe" : "restart review"}
          </span>
          {step.parallelGroup && <span className="plan-flag plan-flag-info">parallel: {step.parallelGroup}</span>}
          {settings && (
            <span className="plan-flag plan-flag-info" title="This step's own settings. They replace the plan's Recovery, Parked steps and Second opinion choices for this step only.">
              {settings}
            </span>
          )}
          {needsOtherThanChain(plan, step) && (
            <span className="plan-flag plan-flag-info" title="This step waits only for these steps. If one of them gets stuck, the steps that do not need it still run.">
              needs {step.dependsOn!.map((id) => `#${id}`).join(" ")}
            </span>
          )}
          {waiting.length > 0 && (
            <span className="plan-flag plan-flag-warn" title="A step it needs is parked or stopped; it starts when that one is done or skipped.">
              waiting on {waiting.map((id) => `#${id}`).join(" ")}
            </span>
          )}
        </div>

        {step.note && <div className={`plan-step-note ${step.status === "failed" ? "plan-ev-bad" : step.status === "parked" ? "plan-ev-warn" : ""}`}>{step.note}</div>}
      </div>
    </li>
  );
}
