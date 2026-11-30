import type { Dispatch, RefObject, SetStateAction } from "react";
import { planEvidenceClass, planEvidenceLabel } from "./planEvidence";
import { notificationBadge } from "./planNotifications";
import type { PlanNotification } from "./plansPanelModel";

/** The bell in the Plans row: a count of new plan results and parked steps, and the list of them to open or dismiss. */
export function PlanNotificationBell({
  bellRef,
  bellOpen,
  setBellOpen,
  notifications,
  dismissNotifications,
  dismissNotification,
  setSelected,
  setOpen,
}: {
  bellRef: RefObject<HTMLDivElement | null>;
  bellOpen: boolean;
  setBellOpen: Dispatch<SetStateAction<boolean>>;
  notifications: PlanNotification[];
  dismissNotifications: (dismissed: PlanNotification[]) => void;
  dismissNotification: (notice: PlanNotification) => void;
  setSelected: Dispatch<SetStateAction<string | null>>;
  setOpen: Dispatch<SetStateAction<boolean>>;
}) {
  const badge = notificationBadge(notifications.length);

  return (
    <div ref={bellRef} className="relative">
      <button
        type="button"
        onClick={() => setBellOpen((current) => !current)}
        aria-label={badge ? `Notifications, ${notifications.length} new` : "Notifications"}
        aria-expanded={bellOpen}
        title="Plan results and parked steps you have not looked at yet"
        className="relative rounded-full w-9 h-9 flex items-center justify-center bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9" />
          <path d="M10.3 21a1.94 1.94 0 0 0 3.4 0" />
        </svg>
        {badge && (
          <span className="absolute -top-1 -right-1 min-w-4 rounded-full bg-amber-500 text-neutral-950 text-[10px] font-semibold leading-4 px-1 text-center">
            {badge}
          </span>
        )}
      </button>

      {bellOpen && (
        <aside
          aria-live="polite"
          aria-label="Recent plan results"
          className="absolute top-full left-0 mt-2 z-[1301] w-[min(26rem,calc(100vw-2rem))] max-h-[70vh] overflow-y-auto rounded-lg border border-neutral-700 bg-neutral-900 p-3 shadow-xl space-y-2"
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
                  : `${notice.stepsDone} of ${notice.stepsTotal} steps - ${new Date(notice.updatedUtc).toLocaleString()}`}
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
              onClick={() => dismissNotification(notice)}
              className="shrink-0 text-neutral-400 hover:text-neutral-100"
            >
              ×
            </button>
          </div>
          <button
            type="button"
            onClick={() => {
              dismissNotification(notice);
              setBellOpen(false);
              setSelected(notice.id);
              setOpen(true);
            }}
            className="mt-3 rounded-md bg-neutral-800 px-3 py-1.5 text-xs text-neutral-200 hover:bg-neutral-700"
          >
            Open plan
          </button>
        </div>
      ))}
        </aside>
      )}
    </div>
  );
}
