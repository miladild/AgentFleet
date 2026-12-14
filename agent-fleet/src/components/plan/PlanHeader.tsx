import { Icon } from "../ui/icons";
import { STATUS_LABEL } from "./planPresentation";
import type { Plan } from "@/wire/plan";

/** The title, the folder, the live link and the status of a plan. */
export function PlanHeader({ plan }: { plan: Plan }) {
  const status = STATUS_LABEL[plan.status] ?? { text: plan.status, className: "" };
  return (
    <div className="plan-head">
      <div className="plan-head-main">
        <h3 className="plan-title">{plan.title}</h3>
        {plan.workingDirectory && <div className="plan-path">{plan.workingDirectory}</div>}
      </div>
      <div className="plan-head-right">
        {plan.status !== "rejected" && (
          <a
            href={`/live/${plan.id}`}
            target="_blank"
            rel="noreferrer"
            title="Watch it live in a page of its own: the plan, then its run"
            className="ui-pill ui-pill-blue plan-live"
          >
            <Icon name="live" size={12} />
            Live
          </a>
        )}
        <span className={`ui-pill ${status.className}`}>{status.text}</span>
      </div>
    </div>
  );
}
