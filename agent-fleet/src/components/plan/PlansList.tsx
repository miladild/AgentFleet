import type { PlanSummary } from "@/wire/plan";
import { planProgressText, statusWords } from "../shared/textFormat";

const DOT: Record<string, string> = {
  "awaiting-approval": "bg-amber-400",
  approved: "bg-sky-400",
  running: "bg-sky-400",
  blocked: "bg-red-400",
  done: "bg-emerald-400",
  rejected: "bg-neutral-500",
};

/** Every plan, newest first, each with a link to watch it live. */
export function PlansList({ plans, onSelect }: { plans: PlanSummary[]; onSelect: (planId: string) => void }) {
  if (plans.length === 0) {
    return (
      <p className="text-sm text-neutral-500">
        No plans yet. Turn on Plan mode and ask for a change: the agent explores, proposes a plan, and waits
        for your approval before touching anything.
      </p>
    );
  }
  return (
    <ul className="space-y-1.5">
      {plans.map((plan) => (
        <li key={plan.id} className="flex items-stretch gap-1.5">
          <button
            type="button"
            onClick={() => onSelect(plan.id)}
            className="min-w-0 flex-1 text-left flex items-center gap-3 bg-neutral-800/50 border border-neutral-800 rounded-md px-3 py-2 hover:bg-neutral-800 transition-colors"
          >
            <span className={`w-2 h-2 rounded-full shrink-0 ${DOT[plan.status] ?? "bg-neutral-500"}`} />
            <span className="min-w-0 flex-1">
              <span className="block text-sm text-neutral-200 truncate">{plan.title}</span>
              <span className="block text-[11px] text-neutral-500">
                {statusWords(plan.status)} - {planProgressText(plan)}
              </span>
            </span>
          </button>
          {plan.status !== "rejected" && (
            <a
              href={`/live/${plan.id}`}
              target="_blank"
              rel="noreferrer"
              title="Watch this plan live"
              className="shrink-0 flex items-center rounded-md px-3 text-xs text-cyan-300 bg-neutral-800/50 border border-neutral-800 hover:bg-neutral-800"
            >
              ◉ Live
            </a>
          )}
        </li>
      ))}
    </ul>
  );
}
