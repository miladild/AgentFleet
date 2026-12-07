import { fitResultStatus, formatFitSize } from "./fitPresentation";
import type { FitJob } from "@/wire/models";
import { CONTEXTS } from "./fitProbeModel";

/** The progress of a measurement job: its size count, a bar, a line per tested size, and a cancel button while it runs. */
export function FitJobProgressBlock({
  job,
  progress,
  position,
  remaining,
  onCancel,
}: {
  job: FitJob;
  progress: number;
  position: number;
  remaining: string;
  onCancel: () => Promise<void>;
}) {
  return (
    <>
      <p className="text-[11px] text-neutral-300">
        {job.state === "running"
          ? `Size ${position} of ${CONTEXTS.length}, about ${remaining === "unknown" ? "unknown" : `${remaining} min`} left`
          : `Measurement ${job.state}${job.reason ? `: ${job.reason}` : "."}`}
      </p>
      <div role="progressbar" aria-label="Context fit measurement progress" aria-valuemin={0} aria-valuemax={CONTEXTS.length} aria-valuenow={progress} className="h-1.5 rounded bg-neutral-700">
        <div className="h-full rounded bg-sky-500" style={{ width: `${(progress / CONTEXTS.length) * 100}%` }} />
      </div>
      <ul className="space-y-1 text-[11px] text-neutral-300">
        {CONTEXTS.map((context) => {
          const result = job.results.find((item) => item.context === context);
          return <li key={context}>{formatFitSize(context)} — {fitResultStatus(result, job.currentContext === context)}</li>;
        })}
      </ul>
      {job.state === "running" && <button type="button" onClick={() => void onCancel()} className="text-[11px] text-red-300 hover:underline">Cancel measuring</button>}
    </>
  );
}
