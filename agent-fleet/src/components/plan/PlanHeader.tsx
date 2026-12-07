import { STATUS_LABEL } from "./planPresentation";
import type { Plan } from "@/wire/plan";

/** The title, the folder, the live link and the status of a plan. */
export function PlanHeader({ plan }: { plan: Plan }) {
  const status = STATUS_LABEL[plan.status] ?? { text: plan.status, className: "border-neutral-600 text-neutral-400" };
  return (
    <div className="px-3 py-2 bg-neutral-900 flex items-start justify-between gap-3">
      <div className="min-w-0">
        <div className="font-medium text-neutral-100">{plan.title}</div>
        {plan.workingDirectory && <div className="text-[11px] font-mono text-neutral-500 truncate">{plan.workingDirectory}</div>}
      </div>
      <span className="shrink-0 flex items-center gap-2">
        {plan.status !== "rejected" && (
          <a
            href={`/live/${plan.id}`}
            target="_blank"
            rel="noreferrer"
            title="Watch it live in a page of its own: the plan, then its run"
            className="text-[11px] px-2 py-0.5 rounded-full border border-cyan-400/50 text-cyan-300 hover:bg-cyan-400/10"
          >
            ◉ Live
          </a>
        )}
        <span className={`text-[11px] px-2 py-0.5 rounded-full border ${status.className}`}>{status.text}</span>
      </span>
    </div>
  );
}
