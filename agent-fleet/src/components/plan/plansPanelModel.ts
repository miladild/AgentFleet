import type { ParkedStepSummary, PlanSummary } from "@/wire/plan";

/** A plan's row in the plan list (see the wire module). */
export type { PlanSummary };

/** A plan summary shown in the notification list, marked as a finished result or as a parked step. */
export type PlanNotification = PlanSummary & {
  notificationKey: string;
  notificationType: "result" | "parked";
  parkedStep?: ParkedStepSummary;
};

/** The localStorage key that remembers which plan notifications this browser has already shown. */
export const NOTIFICATION_STORAGE_KEY ="agent-fleet.seen-plan-notifications.v1";
/** How long a notification stays in the list, in milliseconds: 36 hours. */
export const NOTIFICATION_MAX_AGE_MS =36 * 60 * 60 * 1000;

/** The seen-notification keys stored in localStorage, or an empty list when storage is missing or damaged. */
export function readSeenList(): string[] {
  try {
    const stored = JSON.parse(localStorage.getItem(NOTIFICATION_STORAGE_KEY) ?? "[]");
    return Array.isArray(stored) ? stored.filter((value): value is string => typeof value === "string") : [];
  } catch {
    return [];
  }
}

/** The seen-notification keys as a set, for quick lookup when deciding what is new. */
export function readSeenNotifications(): Set<string> {
  return new Set(readSeenList());
}
