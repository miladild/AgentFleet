import { describeApproval, formatCountdown } from "./approvalPresentation";
import type { Shown } from "./useApprovalList";

const FOCUS = "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-sky-400 focus-visible:ring-offset-2 focus-visible:ring-offset-neutral-950";
const APPROVE = `rounded-full px-3 py-1 text-xs font-medium bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 transition-colors ${FOCUS}`;
const REJECT = `rounded-full px-3 py-1 text-xs bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors ${FOCUS}`;

/** One waiting request: the tool, what it asks, its countdown, and the approve and reject buttons. */
export function ApprovalCard({
  item,
  now,
  failure,
  onDecide,
}: {
  item: Shown;
  now: number;
  failure: string | undefined;
  onDecide: (decision: "approve" | "reject") => void;
}) {
  const titleId = `approval-${item.id}`;
  return (
    <article aria-labelledby={titleId} className="space-y-2 rounded-md border border-amber-500/40 bg-neutral-950 p-3 text-sm shadow-lg">
      <div className="flex items-center justify-between gap-3 text-[11px]">
        <span className="font-mono text-neutral-400">{item.tool}</span>
        <span role="timer" className="tabular-nums text-amber-300">
          Time left {formatCountdown(Math.ceil((item.dueAtMs - now) / 1000))}
        </span>
      </div>
      <p id={titleId} className="break-words text-neutral-100">{describeApproval(item)}</p>
      <pre className="max-h-32 overflow-auto whitespace-pre-wrap break-all rounded border border-neutral-800 bg-neutral-900 p-2 font-mono text-[11px] text-neutral-300">
        {item.arguments}
      </pre>
      {failure && <p className="text-xs text-red-300">{failure}</p>}
      <div className="flex gap-2">
        <button type="button" onClick={() => onDecide("approve")} className={APPROVE}>
          Approve
        </button>
        <button type="button" onClick={() => onDecide("reject")} className={REJECT}>
          Reject
        </button>
      </div>
    </article>
  );
}
