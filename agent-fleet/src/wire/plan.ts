// The plan shapes the backend sends: the plan list row (Planning/Domain/PlanSummary.cs), the statuses a plan can have
// (Planning/Domain/PlanStatus.cs) and the live view's current pick (app/api/live/current/route.ts). The server routes
// and the browser code both read them from here.

import type { PlanEvidence } from "../components/plan/planEvidence";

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
