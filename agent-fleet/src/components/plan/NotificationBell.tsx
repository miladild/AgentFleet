"use client";

import { useRef, useState } from "react";
import { openPanel } from "../panels/panelStore";
import { planProgressText } from "../shared/textFormat";
import { Badge, Pill, type PillTone } from "../ui/Badge";
import { Button } from "../ui/Button";
import { Icon } from "../ui/icons";
import { Popover } from "../ui/Popover";
import { planEvidenceLabel, planEvidenceTone } from "./planEvidence";
import { dismissNotifications, usePlanInbox } from "./planInboxStore";
import { noticeLabel, notificationBadge } from "./planNotifications";

/** The tone of a notice's label: amber for a parked step, green for a finished plan, red for a blocked one. */
function noticeTone(notice: { notificationType: "result" | "parked"; status: string }): PillTone {
  if (notice.notificationType === "parked") return "amber";
  return notice.status === "done" ? "green" : "red";
}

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
          <Badge aria-hidden="true" className="fleet-bell-count">
            {badge}
          </Badge>
        )}
      </Button>

      <Popover open={open} onClose={() => setOpen(false)} anchorRef={ref}>
        <aside aria-live="polite" aria-label="Recent plan results" className="fleet-bell">
          <div className="fleet-bell-head">
            <h2 className="ui-heading">Notifications</h2>
            {notifications.length > 0 && (
              <button type="button" className="ui-link ml-auto" onClick={() => dismissNotifications(notifications)}>
                Clear all
              </button>
            )}
          </div>
          {notifications.length === 0 && <p className="fleet-inbox-empty">Nothing new.</p>}
          {notifications.map((notice) => {
            const evidence = notice.status === "done" && notice.notificationType === "result" ? planEvidenceLabel(notice.evidence) : null;
            return (
              <div key={notice.notificationKey} className="fleet-bell-note">
                <div className="fleet-bell-note-head">
                  <Pill tone={noticeTone(notice)}>{noticeLabel(notice)}</Pill>
                  <button
                    type="button"
                    aria-label="Dismiss plan notification"
                    title="Dismiss"
                    className="ui-btn ui-btn-ghost ui-btn-sm ui-btn-icon"
                    onClick={() => dismissNotifications([notice])}
                  >
                    <Icon name="close" size={14} />
                  </button>
                </div>
                <p className="fleet-bell-title" title={notice.title}>{notice.title}</p>
                <p className="fleet-bell-text">
                  {notice.notificationType === "parked" && notice.parkedStep
                    ? `Step ${notice.parkedStep.stepId} (${notice.parkedStep.title}) needs attention${notice.parkedStep.cause ? ` · ${notice.parkedStep.cause}` : ""}. The plan continues.`
                    : planProgressText(notice)}
                </p>
                {evidence && (
                  <span>
                    <Pill tone={planEvidenceTone(notice.evidence) ?? "plain"}>{evidence}</Pill>
                  </span>
                )}
                <div>
                  <Button
                    size="sm"
                    onClick={() => {
                      dismissNotifications([notice]);
                      setOpen(false);
                      openPanel("plans", { planId: notice.id });
                    }}
                  >
                    Open plan
                  </Button>
                </div>
              </div>
            );
          })}
        </aside>
      </Popover>
    </>
  );
}
