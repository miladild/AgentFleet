import type { SessionSummary } from "@/wire/session";
import { planLinkLabel, relativeTime, type PlanLink } from "./sessionModel";

function SessionLiveLink({ plan }: { plan: PlanLink }) {
  return (
    <a
      href={`/live/${plan.planId}`}
      target="_blank"
      rel="noreferrer"
      onClick={(e) => e.stopPropagation()}
      title={`Watch "${plan.title}" live (${plan.status})`}
      className={`text-[11px] px-1.5 rounded border ${
        plan.status === "running"
          ? "border-cyan-400/60 text-cyan-300 animate-pulse"
          : "border-neutral-700 text-neutral-400 hover:text-cyan-300"
      }`}
    >
      {planLinkLabel(plan.status)}
    </a>
  );
}

/** One saved session in the list. It shows a live link when the session has a plan, and a delete button on hover. */
export function SessionRow({
  session,
  active,
  livePlan,
  onOpen,
  onDelete,
}: {
  session: SessionSummary;
  active: boolean;
  livePlan: PlanLink | undefined;
  onOpen: () => void;
  onDelete: () => void;
}) {
  return (
    <div
      onClick={onOpen}
      className={`group flex items-center justify-between gap-2 px-3 py-2 rounded-md text-sm cursor-pointer border ${
        active
          ? "bg-neutral-800 border-neutral-600"
          : "bg-neutral-900 border-neutral-800 hover:bg-neutral-800/60"
      }`}
    >
      <span className="truncate text-neutral-200">{session.title}</span>
      <span className="flex items-center gap-2 shrink-0">
        {livePlan && <SessionLiveLink plan={livePlan} />}
        <span className="text-xs text-neutral-500">{relativeTime(session.updatedAtUtc)}</span>
        <button
          type="button"
          onClick={(event) => {
            // The row behind the button opens the session; deleting must not.
            event.stopPropagation();
            onDelete();
          }}
          className="opacity-0 group-hover:opacity-100 text-neutral-500 hover:text-red-400 transition-opacity"
          title="Delete session"
        >
          ×
        </button>
      </span>
    </div>
  );
}
