"use client";

import { useRef, useState } from "react";
import { openPanel } from "../panels/panelStore";
import { planProgressText } from "../shared/textFormat";
import { Badge } from "../ui/Badge";
import { Button } from "../ui/Button";
import { Popover } from "../ui/Popover";
import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import { dismissNotifications, usePlanInbox } from "./planInboxStore";
import { notificationBadge } from "./planNotifications";

/** The bell: a count of new plan results and parked steps, and the list of them to open or dismiss. */
export function NotificationBell({ className }: { className?: string }) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLButtonElement>(null);
  const { notifications } = usePlanInbox();
  const badge = notificationBadge(notifications.length);

  return (
    <>
      <Button
        ref={ref}
        variant="ghost"
        iconOnly
        icon="bell"
        className={className}
        onClick={() => setOpen((current) => !current)}
        aria-label={badge ? `Notifications, ${notifications.length} new` : "Notifications"}
        aria-haspopup="dialog"
        aria-expanded={open}
        title="Plan results and parked steps you have not looked at yet"
      >
        {badge && (
          <Badge aria-hidden="true" className="absolute -top-1 -right-1">
            {badge}
          </Badge>
        )}
      </Button>

      <Popover open={open} onClose={() => setOpen(false)} anchorRef={ref}>
        <aside
          aria-live="polite"
          aria-label="Recent plan results"
          className="w-[min(24rem,calc(100vw-2rem))] p-2 space-y-2"
        >
          <div className="flex items-center justify-between px-1">
            <p className="text-xs font-semibold uppercase tracking-wide text-neutral-400">Notifications</p>
            {notifications.length > 0 && (
              <button
                type="button"
                onClick={() => dismissNotifications(notifications)}
                className="text-xs text-neutral-300 hover:text-neutral-100 underline underline-offset-2"
              >
                Clear all
              </button>
            )}
          </div>
          {notifications.length === 0 && <p className="px-1 py-2 text-sm text-neutral-500">Nothing new.</p>}
      {notifications.map((notice) => (
        <div key={notice.notificationKey} className="rounded-lg border border-neutral-700 bg-neutral-900 p-4 text-neutral-100 shadow-xl">
          <div className="flex items-start justify-between gap-3">
            <div className="min-w-0">
              <p className={`text-xs font-semibold uppercase tracking-wide ${notice.notificationType === "parked" ? "text-amber-400" : notice.status === "done" ? "text-emerald-400" : "text-red-400"}`}>
                {notice.notificationType === "parked" ? "Step parked" : `Plan ${notice.status === "done" ? "finished" : "blocked"}`}
              </p>
              <p className="mt-1 truncate text-sm font-medium" title={notice.title}>{notice.title}</p>
              <p className="mt-1 text-xs text-neutral-400">
                {notice.notificationType === "parked" && notice.parkedStep
                  ? `Step ${notice.parkedStep.stepId} (${notice.parkedStep.title}) needs attention${notice.parkedStep.cause ? ` · ${notice.parkedStep.cause}` : ""}. The plan continues.`
                  : planProgressText(notice)}
              </p>
              {notice.status === "done" && planEvidenceLabel(notice.evidence) && (
                <span className={`mt-2 inline-flex rounded-full border px-2 py-0.5 text-[10px] ${planEvidenceClass(notice.evidence)}`}>
                  {planEvidenceLabel(notice.evidence)}
                </span>
              )}
            </div>
            <button
              type="button"
              aria-label="Dismiss plan notification"
              onClick={() => dismissNotifications([notice])}
              className="shrink-0 text-neutral-400 hover:text-neutral-100"
            >
              ×
            </button>
          </div>
          <button
            type="button"
            onClick={() => {
              dismissNotifications([notice]);
              setOpen(false);
              openPanel("plans", { planId: notice.id });
            }}
            className="mt-3 rounded-md bg-neutral-800 px-3 py-1.5 text-xs text-neutral-200 hover:bg-neutral-700"
          >
            Open plan
          </button>
        </div>
      ))}
        </aside>
      </Popover>
    </>
  );
}
