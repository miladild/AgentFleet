"use client";

import { openPanel } from "../panels/panelStore";
import { dismissNotifications, usePlanInbox } from "../plan/planInboxStore";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";

/** Finished and blocked plans and parked steps the user has not looked at. */
export function SinceYouLooked({ className, onNavigate }: { className?: string; onNavigate?: () => void }) {
  const { notifications } = usePlanInbox();
  if (notifications.length === 0) return null;

  return (
    <section className={cx("fleet-inbox-section", className)} aria-label="Since you last looked">
      <h2 className="ui-heading">
        Since you last looked
        <button type="button" className="ui-link ml-auto" onClick={() => dismissNotifications(notifications)}>
          Clear all
        </button>
      </h2>
      {notifications.map((notice) => (
        <div key={notice.notificationKey} className="flex items-center">
          <button
            type="button"
            className="fleet-inbox-item"
            onClick={() => {
              dismissNotifications([notice]);
              openPanel("plans", { planId: notice.id });
              onNavigate?.();
            }}
          >
            <Icon name={notice.notificationType === "parked" ? "pause" : "checkCircle"} size={14} />
            <span className="truncate">{notice.title}</span>
            <span className="fleet-inbox-note">
              {notice.notificationType === "parked" ? "Step parked" : `Plan ${notice.status === "done" ? "finished" : "blocked"}`}
            </span>
          </button>
          <button type="button" className="ui-btn ui-btn-ghost ui-btn-sm ui-btn-icon" aria-label={`Dismiss: ${notice.title}`} onClick={() => dismissNotifications([notice])}>
            <Icon name="close" size={14} />
          </button>
        </div>
      ))}
    </section>
  );
}
