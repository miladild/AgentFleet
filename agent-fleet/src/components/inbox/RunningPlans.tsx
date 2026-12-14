"use client";

import { openPanel } from "../panels/panelStore";
import { usePlanInbox } from "../plan/planInboxStore";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";

/** The plans that are running now, with how far each has got. Says so when none is running. */
export function RunningPlans({ className, onNavigate }: { className?: string; onNavigate?: () => void }) {
  const { plans } = usePlanInbox();
  const running = plans.filter((plan) => plan.status === "approved" || plan.status === "running");

  return (
    <section className={cx("fleet-inbox-section", className)} aria-label="Running">
      <h2 className="ui-heading">Running</h2>
      {running.length === 0 && <p className="fleet-inbox-empty">No plan is running.</p>}
      {running.map((plan) => (
        <button
          key={plan.id}
          type="button"
          className="fleet-inbox-item fleet-inbox-run"
          title={plan.title}
          onClick={() => {
            openPanel("plans", { planId: plan.id });
            onNavigate?.();
          }}
        >
          <Icon name="loader" size={15} />
          <span className="fleet-inbox-title">{plan.title}</span>
          <span className="fleet-inbox-when">
            {plan.stepsDone} of {plan.stepsTotal}
          </span>
        </button>
      ))}
    </section>
  );
}
