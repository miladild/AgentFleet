import type { SessionSummary } from "@/wire/session";
import { cx } from "../ui/cx";
import { planLinkLabel, relativeTime, type PlanLink } from "./sessionModel";

/** The plan of a session, linked to its live view: "live" while the plan runs, "view" once it has finished. */
function SessionLiveLink({ plan }: { plan: PlanLink }) {
  return (
    <a
      href={`/live/${plan.planId}`}
      target="_blank"
      rel="noreferrer"
      title={`Watch "${plan.title}" live (${plan.status})`}
      className={cx("sess-link", plan.status === "running" && "running")}
    >
      {planLinkLabel(plan.status)}
    </a>
  );
}

/** One saved session in the list: its title and age, a plan link when it has a plan, and a delete button. */
export function SessionRow({
  session,
  active,
  opening,
  livePlan,
  onOpen,
  onDelete,
}: {
  session: SessionSummary;
  active: boolean;
  /** Clicked and still on its way to the screen. */
  opening?: boolean;
  livePlan: PlanLink | undefined;
  onOpen: () => void;
  onDelete: () => void;
}) {
  return (
    <li className={cx("sess-row", active && "current")}>
      <button
        type="button"
        className="sess-open"
        onClick={onOpen}
        aria-current={active ? "true" : undefined}
        aria-busy={opening || undefined}
        title={session.title}
      >
        <span className="sess-title">{session.title}</span>
        <span className="sess-time">{relativeTime(session.updatedAtUtc)}</span>
      </button>
      {livePlan && <SessionLiveLink plan={livePlan} />}
      <button type="button" className="sess-del" aria-label="Delete session" title="Delete session" onClick={onDelete}>
        ×
      </button>
    </li>
  );
}
