import type { Plan } from "../plan/PlanCard";

/** A plan as the live view holds it: the plan plus when it was created and approved, where the backend sends that. */
export type LivePlan = Plan & { approvedUtc?: string | null; createdUtc?: string | null };
