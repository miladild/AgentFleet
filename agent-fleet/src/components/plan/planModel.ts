import type { PlanEvidence } from "./planEvidence";
import type { PlanRequirement } from "./planRequirements";

/** One step of a plan as the plan card shows it: its text, the files it names, its check, its status and its own recovery choices. */
export type PlanStep = {
  id: number;
  title: string;
  detail: string;
  files: string[];
  verify: string | null;
  /** The check as it was saved, when the fleet changed it because it could not run or finish. */
  originalVerify?: string | null;
  tier: string;
  machine?: string | null;
  parallelGroup?: string | null;
  kind?: string | null;
  /** The numbers of the steps this one waits for. Every step has them once the plan is read from the backend. */
  dependsOn?: number[] | null;
  retrySafe?: boolean;
  /** This step's own choices, when it has any; else the plan's apply. */
  autoRetries?: number | null;
  rescue?: string | null;
  review?: string | null;
  evidence?: PlanEvidence | null;
  status: string;
  note: string | null;
  attempts: number;
};

/** One entry of a plan's run log: what happened, when, and the details the run recorded for it. */
export type PlanRunEvent = {
  atUtc: string;
  stepId: number | null;
  attempt: number | null;
  kind: string;
  tier: string | null;
  node: string | null;
  modelNode?: string | null;
  model?: string | null;
  contextCeiling?: number | null;
  loopGuardNotes?: number | null;
  workspaceNode?: string | null;
  failureClass?: string | null;
  failureSignature?: string | null;
  failureSignatureSize?: number | null;
  filesChanged?: number | null;
  toolCalls?: number | null;
  editToolCalled?: boolean | null;
  /** The repair ladder: 1 the requested tier, 2 the hub model in the same conversation, 3 a fresh conversation. */
  rung?: number | null;
  /** The round within that rung: the model works, then the approved check runs. */
  round?: number | null;
  changedFiles?: string[] | null;
  /** On a round-classified event: the working time of the round, its model call and its check. */
  durationSeconds?: number | null;
  /** On a check event: the outcome class of the check's run, by name, such as time-limit; null in older logs. */
  outcomeClass?: string | null;
  /** On a check event: how long the check ran, in seconds; null in older logs. */
  seconds?: number | null;
  /** On a check-healed event: the check as it was, and the check the step has from now on. */
  checkBefore?: string | null;
  checkAfter?: string | null;
  detail: string;
};

/** A plan as the plan card and panel read it from the backend. */
export type Plan = {
  id: string;
  title: string;
  goal: string;
  status: string;
  workingDirectory: string | null;
  assumptions: string[];
  openQuestions: string[];
  risks: string[];
  /** The requirement list, when the test-first setting made one; each row names the tests that cover it. */
  requirements?: PlanRequirement[] | null;
  diagram: string | null;
  diagramNote: string | null;
  steps: PlanStep[];
  updatedUtc: string;
  events?: PlanRunEvent[] | null;
  exportedPlanPath?: string | null;
  contextId?: string | null;
  recoveryScope?: string | null;
  /** What the runner does with a check that is broken, not failing: "auto" fixes it, "ask" parks the step with the proposal. */
  healChecks?: string | null;
  autoRetries?: number | null;
  review?: string | null;
  evidence?: PlanEvidence | null;
  runDeadlineUtc?: string | null;
};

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
