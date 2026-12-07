import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import type { Plan } from "@/wire/plan";
import { needsOtherThanChain, waitingOn } from "./planModel";
import { STEP_ICON } from "./planPresentation";

/** The numbered list of a plan's steps, with each step's status, evidence, retry, dependency and check details. */
export function PlanSteps({ plan, done }: { plan: Plan; done: number }) {
  return (
    <div>
      <div className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">
        Steps ({done} of {plan.steps.length} done)
      </div>
      <ol className="space-y-2">
        {plan.steps.map((step) => {
          const icon = STEP_ICON[step.status] ?? STEP_ICON.pending;
          return (
            <li key={step.id} className="flex gap-2">
              <span className={`w-4 text-center ${icon.className}`} title={step.status}>
                {icon.glyph}
              </span>
              <div className="min-w-0 flex-1">
                <div className="text-xs text-neutral-200">
                  {step.id}. {step.title}{" "}
                  {step.kind === "tests" && (
                    <span className="ml-1 rounded bg-violet-400/10 px-1 text-[10px] text-violet-300">tests</span>
                  )}
                  <span className="text-[10px] text-neutral-500">({step.tier})</span>
                  {step.status === "done" && planEvidenceLabel(step.evidence) && (
                    <span className={`ml-1 inline-flex rounded-full border px-1.5 py-0.5 text-[10px] ${planEvidenceClass(step.evidence)}`}>
                      {planEvidenceLabel(step.evidence)}
                    </span>
                  )}
                  <span
                    className={`ml-1 text-[10px] ${step.retrySafe ? "text-emerald-400" : "text-amber-400"}`}
                    title={step.retrySafe ? "This local step may resume automatically after a backend restart." : "If the backend restarts during this step, it will stop for review before retrying."}
                  >
                    {step.retrySafe ? "restart-safe" : "restart review"}
                  </span>
                  {step.parallelGroup && (
                    <span className="ml-1 text-[10px] text-violet-300">parallel: {step.parallelGroup}</span>
                  )}
                  {(step.autoRetries != null || step.rescue || step.review) && (
                    <span
                      className="ml-1 text-[10px] text-sky-300"
                      title="This step's own settings. They replace the plan's Recovery, Parked steps and Second opinion choices for this step only."
                    >
                      {[
                        step.autoRetries != null ? (step.autoRetries === 0 ? "no auto retry" : `${step.autoRetries} auto retr${step.autoRetries === 1 ? "y" : "ies"}`) : null,
                        step.rescue ? (step.rescue === "worker-only" ? "worker only" : "hub rescue") : null,
                        step.review ? (step.review === "off" ? "no second opinion" : "second opinion") : null,
                      ].filter(Boolean).join(" · ")}
                    </span>
                  )}
                  {needsOtherThanChain(plan, step) && (
                    <span
                      className="ml-1 text-[10px] text-sky-300"
                      title="This step waits only for these steps. If one of them gets stuck, the steps that do not need it still run."
                    >
                      needs {step.dependsOn!.map((id) => `#${id}`).join(" ")}
                    </span>
                  )}
                  {waitingOn(plan.steps, step).length > 0 && (
                    <span className="ml-1 text-[10px] text-amber-400" title="A step it needs is parked or stopped; it starts when that one is done or skipped.">
                      waiting on {waitingOn(plan.steps, step).map((id) => `#${id}`).join(" ")}
                    </span>
                  )}
                </div>
                {step.detail && <div className="text-[11px] text-neutral-400">{step.detail}</div>}
                {step.files.length > 0 && (
                  <div className="text-[11px] font-mono text-neutral-500 break-all">{step.files.join(", ")}</div>
                )}
                {step.verify && (
                  <div className="text-[11px] font-mono text-neutral-500">
                    {step.id === plan.steps[plan.steps.length - 1]?.id ? "runner final validation: " : "verify: "}{step.verify}
                  </div>
                )}
                {step.originalVerify && (
                  <div className="text-[11px] font-mono text-emerald-300/80" title="The fleet changed this step's check because it could not run or finish. The original is kept here and in the run log.">
                    check changed by the fleet, was: {step.originalVerify}
                  </div>
                )}
                {step.note && (
                  <div className={`text-[11px] ${step.status === "failed" ? "text-red-400" : step.status === "parked" ? "text-amber-400" : "text-neutral-400"}`}>
                    {step.note}
                  </div>
                )}
              </div>
            </li>
          );
        })}
      </ol>
    </div>
  );
}
