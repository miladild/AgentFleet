"use client";

import { useEffect, useRef, useState } from "react";
import { mergeNotifications, rememberDismissed } from "./planNotifications";
import { PlanNotificationBell } from "./PlanNotificationBell";
import { PlansDialog } from "./PlansDialog";
import {
  NOTIFICATION_MAX_AGE_MS,
  NOTIFICATION_STORAGE_KEY,
  readSeenList,
  readSeenNotifications,
  type PlanNotification,
  type PlanSummary,
} from "./plansPanelModel";

/** Every plan the agent has proposed, newest first, so a run left going overnight can be
 * checked in the morning: what was planned, what got done, and where it stopped. */
export function PlansPanel() {
  const [open, setOpen] = useState(false);
  const [plans, setPlans] = useState<PlanSummary[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [notifications, setNotifications] = useState<PlanNotification[]>([]);
  const [bellOpen, setBellOpen] = useState(false);
  const bellRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!bellOpen) return;
    const closeOutside = (event: MouseEvent) => {
      if (bellRef.current && !bellRef.current.contains(event.target as Node)) setBellOpen(false);
    };
    const closeOnEscape = (event: KeyboardEvent) => {
      if (event.key === "Escape") setBellOpen(false);
    };
    document.addEventListener("mousedown", closeOutside);
    document.addEventListener("keydown", closeOnEscape);
    return () => {
      document.removeEventListener("mousedown", closeOutside);
      document.removeEventListener("keydown", closeOnEscape);
    };
  }, [bellOpen]);

  useEffect(() => {
    let stopped = false;
    const loadRecentCompletions = () =>
      fetch("/api/plans", { cache: "no-store" })
        .then((res) => (res.ok ? res.json() : Promise.reject(new Error("Could not load plans"))))
        .then((data: PlanSummary[]) => {
          if (stopped) return;
          const seen = readSeenNotifications();
          const cutoff = Date.now() - NOTIFICATION_MAX_AGE_MS;
          const results = data
            .filter((plan) => plan.status === "done" || plan.status === "blocked")
            .filter((plan) => Date.parse(plan.updatedUtc) >= cutoff)
            .map((plan) => ({ ...plan, notificationType: "result" as const, notificationKey: `${plan.id}:${plan.status}:${plan.updatedUtc}` }));
          const parked = data.flatMap((plan) => (plan.parkedSteps ?? []).map((step) => ({
            ...plan,
            notificationType: "parked" as const,
            parkedStep: step,
            notificationKey: `${plan.id}:parked:${step.stepId}:${step.parkedAtUtc ?? "unknown"}`,
          })));
          const recent = [...results, ...parked]
            .filter((plan) => !seen.has(plan.notificationKey));
          setNotifications((current) => mergeNotifications(current, recent));
        })
        .catch(() => {});

    loadRecentCompletions();
    const interval = setInterval(loadRecentCompletions, 15_000);
    return () => {
      stopped = true;
      clearInterval(interval);
    };
  }, []);

  useEffect(() => {
    if (!open) return;
    let stopped = false;
    const load = () =>
      fetch("/api/plans", { cache: "no-store" })
        .then((res) => res.json())
        .then((data: PlanSummary[]) => !stopped && setPlans(data))
        .catch(() => {});
    load();
    const interval = setInterval(load, 4000);
    return () => {
      stopped = true;
      clearInterval(interval);
    };
  }, [open]);

  const waiting = plans.filter((p) => p.status === "awaiting-approval").length;

  const dismissNotifications = (dismissed: PlanNotification[]) => {
    try {
      localStorage.setItem(NOTIFICATION_STORAGE_KEY, JSON.stringify(rememberDismissed(readSeenList(), dismissed.map((notice) => notice.notificationKey))));
    } catch {
      // The notices can still be dismissed for this page even if browser storage is disabled.
    }
    const keys = new Set(dismissed.map((notice) => notice.notificationKey));
    setNotifications((current) => current.filter((item) => !keys.has(item.notificationKey)));
  };

  const dismissNotification = (notice: PlanNotification) => dismissNotifications([notice]);

  return (
    <>
      <div className="flex items-center gap-2">
        <button
          type="button"
          onClick={() => setOpen(true)}
          title="Plans the agent has proposed, and how far each one got"
          className="rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
        >
          Plans
          {waiting > 0 && (
            <span className="ml-2 inline-block min-w-4 rounded-full bg-amber-500/20 text-amber-300 text-[11px] px-1.5">
              {waiting}
            </span>
          )}
        </button>
        <a
          href="/live"
          target="_blank"
          rel="noreferrer"
          title="Watch the fleet live in a page of its own: a plan being worked out, or one running"
          className="rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-cyan-300 border border-cyan-500/40 hover:bg-neutral-700 transition-colors"
        >
          ◉ Live
        </a>
        <PlanNotificationBell
          bellRef={bellRef}
          bellOpen={bellOpen}
          setBellOpen={setBellOpen}
          notifications={notifications}
          dismissNotifications={dismissNotifications}
          dismissNotification={dismissNotification}
          setSelected={setSelected}
          setOpen={setOpen}
        />
      </div>

      {open && (
        <PlansDialog setOpen={setOpen} selected={selected} setSelected={setSelected} plans={plans} />
      )}
    </>
  );
}
