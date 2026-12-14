"use client";

import { openPanel } from "../panels/panelStore";
import { usePlanInbox } from "../plan/planInboxStore";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";

/** The plans that are running now, with how far each has got. */
export function RunningPlans({ className, onNavigate }: { className?: string; onNavigate?: () => void }) {
  const { plans } = usePlanInbox();
  const running = plans.filter((plan) => plan.status === "approved" || plan.status === "running");
  if (running.length === 0) return null;

  return (
    <section className={cx("fleet-inbox-section", className)} aria-label="Running">
      <h2 className="ui-heading">Running</h2>
      {running.map((plan) => (
        <button
          key={plan.id}
          type="button"
          className="fleet-inbox-item"
          onClick={() => {
            openPanel("plans", { planId: plan.id });
            onNavigate?.();
          }}
        >
          <Icon name="loader" size={14} className="text-ui-blue" />
          <span className="truncate">{plan.title}</span>
          <span className="fleet-inbox-note">
            {plan.stepsDone} of {plan.stepsTotal} steps
          </span>
        </button>
      ))}
    </section>
  );
}
