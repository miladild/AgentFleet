"use client";

import { useWaitingApprovals } from "../approvals/approvalStore";
import { useSessions } from "../chatPage/sessionStore";
import { openPanel } from "../panels/panelStore";
import { usePlanInbox } from "../plan/planInboxStore";
import { Badge } from "../ui/Badge";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";

/** What waits for the user: tool calls to approve and plans to approve or unblock. Shows nothing when nothing does, unless asked to show the empty line. */
export function NeedsYou({ className, onNavigate, showEmpty }: { className?: string; onNavigate?: () => void; showEmpty?: boolean }) {
  const approvals = useWaitingApprovals();
  const { plans } = usePlanInbox();
  const { openSession } = useSessions();
  const waiting = plans.filter((plan) => plan.status === "awaiting-approval" || plan.status === "blocked");
  const count = approvals.length + waiting.length;
  if (count === 0 && !showEmpty) return null;

  return (
    <section className={cx("fleet-inbox-section", className)} aria-label="Needs you">
      <h2 className="ui-heading">
        Needs you {count > 0 && <Badge>{count}</Badge>}
      </h2>
      {count === 0 && <p className="fleet-inbox-empty">Nothing needs you right now. Approvals and plans that wait for you show up here first.</p>}
      {approvals.map((approval) => (
        <button
          key={approval.id}
          type="button"
          className="fleet-inbox-item fleet-inbox-need"
          title={`Allow ${approval.tool}?`}
          onClick={() => {
            openSession(approval.contextId);
            onNavigate?.();
          }}
        >
          <Icon name="alert" size={15} />
          <span className="fleet-inbox-title">Allow {approval.tool}?</span>
          <span className="fleet-inbox-note">Waiting for your answer in its chat</span>
        </button>
      ))}
      {waiting.map((plan) => (
        <button
          key={plan.id}
          type="button"
          className="fleet-inbox-item fleet-inbox-need"
          title={plan.title}
          onClick={() => {
            openPanel("plans", { planId: plan.id });
            onNavigate?.();
          }}
        >
          <Icon name="pause" size={15} />
          <span className="fleet-inbox-title">{plan.title}</span>
          <span className="fleet-inbox-note">{plan.status === "blocked" ? "Plan blocked" : "Plan waiting for your approval"}</span>
        </button>
      ))}
    </section>
  );
}
