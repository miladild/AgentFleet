"use client";

import { planEvidenceLabel } from "../plan/planEvidence";
import { dismissNotifications, usePlanInbox } from "../plan/planInboxStore";
import { noticeLabel } from "../plan/planNotifications";
import { openPanel } from "../panels/panelStore";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";

/** Finished and blocked plans and parked steps the user has not looked at. Says so when there are none. */
export function SinceYouLooked({ className, onNavigate }: { className?: string; onNavigate?: () => void }) {
  const { notifications } = usePlanInbox();

  return (
    <section className={cx("fleet-inbox-section", className)} aria-label="Since you last looked">
      <h2 className="ui-heading">
        Since you last looked
        {notifications.length > 0 && (
          <button type="button" className="ui-link ml-auto" onClick={() => dismissNotifications(notifications)}>
            Clear all
          </button>
        )}
      </h2>
      {notifications.length === 0 && <p className="fleet-inbox-empty">Nothing new.</p>}
      {notifications.map((notice) => {
        const parked = notice.notificationType === "parked";
        const evidence = notice.status === "done" && !parked ? planEvidenceLabel(notice.evidence) : null;
        return (
          <div key={notice.notificationKey} className="fleet-inbox-row">
            <button
              type="button"
              className="fleet-inbox-item"
              title={notice.title}
              onClick={() => {
                dismissNotifications([notice]);
                openPanel("plans", { planId: notice.id });
                onNavigate?.();
              }}
            >
              <Icon name={parked ? "pause" : "checkCircle"} size={15} />
              <span className="fleet-inbox-title">{notice.title}</span>
              <span className="fleet-inbox-note">
                {parked && notice.parkedStep
                  ? `Step ${notice.parkedStep.stepId} needs attention${notice.parkedStep.cause ? ` · ${notice.parkedStep.cause}` : ""}`
                  : `${noticeLabel(notice)}: ${notice.stepsDone} of ${notice.stepsTotal} steps${evidence ? ` · ${evidence}` : ""}`}
              </span>
            </button>
            <button
              type="button"
              className="ui-btn ui-btn-ghost ui-btn-sm ui-btn-icon"
              aria-label={`Dismiss: ${notice.title}`}
              title="Dismiss"
              onClick={() => dismissNotifications([notice])}
            >
              <Icon name="close" size={14} />
            </button>
          </div>
        );
      })}
    </section>
  );
}
