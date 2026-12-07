import type { Plan, PlanStep } from "@/wire/plan";

/** The ids of the steps a pending step waits for that are parked or stopped. */
export function waitingOn(steps: PlanStep[], step: PlanStep): number[] {
  if (step.status !== "pending") return [];
  return (step.dependsOn ?? []).filter((id) => {
    const dependency = steps.find((candidate) => candidate.id === id);
    return dependency?.status === "parked" || dependency?.status === "failed";
  });
}

/** Whether a step waits for something other than the step before it (the usual chain, and the last step for all). */
export function needsOtherThanChain(plan: Plan, step: PlanStep): boolean {
  const own = step.dependsOn ?? [];
  const last = plan.steps[plan.steps.length - 1]?.id;
  if (own.length === 0 || step.id === last) return false;
  return !(own.length === 1 && own[0] === step.id - 1);
}
