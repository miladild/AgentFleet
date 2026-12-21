"use client";

import type { PlanSummary } from "@/wire/plan";
import { getJson } from "../shared/apiClient";
import { shareEqual } from "../shared/shareEqual";
import { createStore, useStore } from "../shared/store";
import { usePolling } from "../shared/usePolling";
import { mergeNotifications, rememberDismissed } from "./planNotifications";
import { NOTIFICATION_MAX_AGE_MS, NOTIFICATION_STORAGE_KEY, readSeenList, readSeenNotifications, type PlanNotification } from "./plansPanelModel";

/** The plans as last read, newest first, and the results and parked steps the user has not looked at. */
export type PlanInbox = { plans: PlanSummary[]; notifications: PlanNotification[] };

const store = createStore<PlanInbox>({ plans: [], notifications: [] });

/** Takes a fresh plan list: keeps it, and adds what finished or got stuck since the user last looked. */
export function receivePlans(plans: PlanSummary[]) {
  const seen = readSeenNotifications();
  const cutoff = Date.now() - NOTIFICATION_MAX_AGE_MS;
  const results = plans
    .filter((plan) => plan.status === "done" || plan.status === "blocked")
    .filter((plan) => Date.parse(plan.updatedUtc) >= cutoff)
    .map((plan) => ({ ...plan, notificationType: "result" as const, notificationKey: `${plan.id}:${plan.status}:${plan.updatedUtc}` }));
  const parked = plans.flatMap((plan) => (plan.parkedSteps ?? []).map((step) => ({
    ...plan,
    notificationType: "parked" as const,
    parkedStep: step,
    notificationKey: `${plan.id}:parked:${step.stepId}:${step.parkedAtUtc ?? "unknown"}`,
  })));
  const recent = [...results, ...parked].filter((plan) => !seen.has(plan.notificationKey));
  // A list that has not changed since the last read keeps the one held, so the plan lists and badges are not redrawn.
  store.set((current) => shareEqual(current, { plans, notifications: mergeNotifications(current.notifications, recent) }));
}

/** Drops notices and remembers them in this browser, so they do not come back. */
export function dismissNotifications(dismissed: PlanNotification[]) {
  try {
    localStorage.setItem(NOTIFICATION_STORAGE_KEY, JSON.stringify(rememberDismissed(readSeenList(), dismissed.map((notice) => notice.notificationKey))));
  } catch {
    // The notices can still be dismissed for this page even if browser storage is disabled.
  }
  const keys = new Set(dismissed.map((notice) => notice.notificationKey));
  store.set((current) => ({ ...current, notifications: current.notifications.filter((item) => !keys.has(item.notificationKey)) }));
}

/** Reads the plan list every 15 seconds. Mounted once, by the page. */
export function usePlanInboxSource() {
  usePolling((isCurrent) =>
    getJson<PlanSummary[]>("/api/plans")
      .then((res) => (res.ok ? res.data : Promise.reject(new Error("Could not load plans"))))
      .then((plans: PlanSummary[]) => {
        if (isCurrent()) receivePlans(plans);
      })
      .catch(() => {}),
  15_000);
}

export function usePlanInbox(): PlanInbox {
  return useStore(store);
}

/** How many plans wait for the user's approval. */
export function waitingPlanCount(plans: PlanSummary[]): number {
  return plans.filter((plan) => plan.status === "awaiting-approval").length;
}
