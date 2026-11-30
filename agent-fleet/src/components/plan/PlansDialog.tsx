import { PlanCard } from "./PlanCard";
import type { PlanSummary } from "./plansPanelModel";

const DOT: Record<string, string> = {
  "awaiting-approval": "bg-amber-400",
  approved: "bg-sky-400",
  running: "bg-sky-400",
  blocked: "bg-red-400",
  done: "bg-emerald-400",
  rejected: "bg-neutral-500",
};

/** The Plans window: the list of plans, or one plan opened in full. */
export function PlansDialog({
  setOpen,
  selected,
  setSelected,
  plans,
}: {
  setOpen: (open: boolean) => void;
  selected: string | null;
  setSelected: (id: string | null) => void;
  plans: PlanSummary[];
}) {
  return (
    <div
      className="fixed inset-y-0 left-0 right-[420px] z-50 flex items-center justify-center bg-black/60 p-6"
      onClick={() => setOpen(false)}
    >
      <div
        className="bg-neutral-900 text-neutral-100 rounded-lg max-w-2xl w-full max-h-[85vh] overflow-y-auto p-6"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="flex items-center justify-between mb-4">
          <h2 className="text-sm font-medium text-neutral-300">
            {selected ? "Plan" : "Plans"}
          </h2>
          <div className="flex items-center gap-4">
            {selected && (
              <button
                type="button"
                onClick={() => setSelected(null)}
                className="text-neutral-400 hover:text-neutral-100"
              >
                Back to list
              </button>
            )}
            <button type="button" onClick={() => setOpen(false)} className="text-neutral-400 hover:text-neutral-100">
              Close
            </button>
          </div>
        </div>

        {selected ? (
          <PlanCard planId={selected} />
        ) : plans.length === 0 ? (
          <p className="text-sm text-neutral-500">
            No plans yet. Turn on Plan mode and ask for a change: the agent explores, proposes a plan, and waits
            for your approval before touching anything.
          </p>
        ) : (
          <ul className="space-y-1.5">
            {plans.map((plan) => (
              <li key={plan.id} className="flex items-stretch gap-1.5">
                <button
                  type="button"
                  onClick={() => setSelected(plan.id)}
                  className="min-w-0 flex-1 text-left flex items-center gap-3 bg-neutral-800/50 border border-neutral-800 rounded-md px-3 py-2 hover:bg-neutral-800 transition-colors"
                >
                  <span className={`w-2 h-2 rounded-full shrink-0 ${DOT[plan.status] ?? "bg-neutral-500"}`} />
                  <span className="min-w-0 flex-1">
                    <span className="block text-sm text-neutral-200 truncate">{plan.title}</span>
                    <span className="block text-[11px] text-neutral-500">
                      {plan.status.replace("-", " ")} - {plan.stepsDone} of {plan.stepsTotal} steps -{" "}
                      {new Date(plan.updatedUtc).toLocaleString()}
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
        )}
      </div>
    </div>
  );
}
