// The plan shapes the backend sends: the plan list row (Planning/Domain/PlanSummary.cs), the statuses a plan can have
// (Planning/Domain/PlanStatus.cs) and the live view's current pick (app/api/live/current/route.ts). The server routes
// and the browser code both read them from here. The plan record itself (Planning/Domain/PlanRecord.cs, PlanStep.cs,
// PlanRequirement.cs) lives here too.

import type { PlanRunEvent } from "./runEvents";

/** The statuses a plan can have, as the backend writes them (Planning/Domain/PlanStatus.cs). */
export type PlanStatus = "awaiting-approval" | "approved" | "running" | "blocked" | "done" | "rejected";

/** A step that is parked: stuck, and waiting for the user to retry it or skip it (Planning/Domain/PlanSummary.cs). */
export type ParkedStepSummary = {
  stepId: number;
  title: string;
  parkedAtUtc: string | null;
  cause: string | null;
};

/** A plan's row in the plan list (Planning/Domain/PlanSummary.cs). */
export type PlanSummary = {
  id: string;
  title: string;
  status: PlanStatus;
  stepsDone: number;
  stepsTotal: number;
  /** How many steps are parked. The backend always sends it; it is optional so narrower fixtures still fit. */
  stepsParked?: number;
  updatedUtc: string;
  contextId?: string | null;
  parkedSteps?: ParkedStepSummary[] | null;
  evidence?: PlanEvidence | null;
};

/**
 * The statuses of a plan that is still moving. The live views poll while a plan has one of these and stop once it is
 * done or rejected. Kept as plain strings so a list read from the backend can be checked without a cast.
 */
export const LIVE_STATUSES: Set<string> = new Set(["awaiting-approval", "approved", "running", "blocked"]);

/** What the live view should show now, as the current-plan route answers it (app/api/live/current/route.ts). */
export type LiveCurrent =
  | { kind: "plan"; planId: string; status: PlanStatus; title: string; contextId: string | null }
  | { kind: "planning"; contextId: string; title: string; ended: boolean }
  | { kind: "none" };

/** How a finished plan was checked: by its own tests only, or also by a second opinion that agreed. */
export type PlanEvidence = "own-check-only" | "second-opinion-agreed";

/** A requirement the plan's tests must cover, with the names of the tests that cover it (Planning/Domain/PlanRequirement.cs). */
export type PlanRequirement = { id: string; text: string; coveredBy: string[] };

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
  startedUtc?: string | null;
  completedUtc?: string | null;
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
  createdUtc?: string;
  updatedUtc: string;
  approvedUtc?: string | null;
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

