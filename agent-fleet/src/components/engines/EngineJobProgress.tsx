import type { EngineJob } from "@/wire/engines";
import { jobLine, jobPercent } from "./enginesPresentation";

const ENDED_CLASS = { done: "text-emerald-400", failed: "text-red-300", cancelled: "text-neutral-400" };

/** A job's progress with a cancel link while it runs, or how it ended. Without `onCancel` the link is not shown. */
export function EngineJobProgress({ job, onCancel }: { job: EngineJob; onCancel?: () => void }) {
  if (job.state !== "running") return <p className={`text-[11px] ${ENDED_CLASS[job.state]}`}>{jobLine(job)}</p>;

  const percent = jobPercent(job);
  return (
    <div className="space-y-1">
      <div className="flex items-center justify-between gap-2 text-[11px] text-sky-300">
        <span className="min-w-0 break-words">
          {jobLine(job)}
          {percent !== null && ` · ${percent}%`}
        </span>
        {onCancel && (
          <button type="button" onClick={onCancel} className="text-neutral-400 hover:text-red-300">
            Cancel
          </button>
        )}
      </div>
      {percent !== null && (
        <div className="h-1.5 rounded-full bg-neutral-800 overflow-hidden">
          <div className="h-full bg-sky-500 transition-all" style={{ width: `${Math.max(percent, 2)}%` }} />
        </div>
      )}
    </div>
  );
}
