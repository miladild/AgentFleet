import type { ParkedStepSummary, PlanSummary } from "@/wire/plan";

/** A plan's row in the plan list (see the wire module). */
export type { PlanSummary };

export type PlanNotification = PlanSummary & {
  notificationKey: string;
  notificationType: "result" | "parked";
  parkedStep?: ParkedStepSummary;
};

export const NOTIFICATION_STORAGE_KEY = "agent-fleet.seen-plan-notifications.v1";
export const NOTIFICATION_MAX_AGE_MS = 36 * 60 * 60 * 1000;

export function readSeenList(): string[] {
  try {
    const stored = JSON.parse(localStorage.getItem(NOTIFICATION_STORAGE_KEY) ?? "[]");
    return Array.isArray(stored) ? stored.filter((value): value is string => typeof value === "string") : [];
  } catch {
    return [];
  }
}

export function readSeenNotifications(): Set<string> {
  return new Set(readSeenList());
}
