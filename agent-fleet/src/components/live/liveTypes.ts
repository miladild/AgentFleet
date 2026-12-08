import type { Plan } from "@/wire/plan";

/** A plan as the live view holds it: the plan plus when it was created and approved, where the backend sends that. */
export type LivePlan = Plan & { approvedUtc?: string | null; createdUtc?: string | null };

/** One request to the planning model, from its start to its end, with the plan it produced if it produced one. */
export type Turn = {
  startId: number;
  startedAt: string;
  lastAt: string;
  surface: string | null;
  request: string | null;
  planning: boolean;
  planId: string | null;
  ended: boolean;
  answer: string | null;
};
