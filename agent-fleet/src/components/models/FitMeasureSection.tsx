import type { FitLatestResult } from "@/wire/models";
import type { FitJob } from "@/wire/models";
import { fitJobProgress } from "./fitProbeModel";
import { FitJobProgressBlock } from "./FitJobProgressBlock";
import { FitRecommendation } from "./FitRecommendation";
import type { FitSave } from "./useFitSave";

/** The panel that shows a context measurement: its progress while a job runs, and the recommendation once a result exists. */
export function FitMeasureSection({
  job,
  latest,
  currentContext,
  modelChanged,
  save,
  onClose,
  onCancel,
}: {
  job: FitJob | null;
  latest: FitLatestResult | null;
  currentContext: number;
  modelChanged: boolean;
  save: FitSave;
  onClose: () => void;
  onCancel: () => Promise<void>;
}) {
  const { progress, position, remaining } = fitJobProgress(job, Date.now());
  return (
    <section aria-label="Context fit measurement" className="rounded border border-neutral-700 bg-neutral-900/70 p-2 space-y-2">
      <div className="flex items-center justify-between gap-2">
        <h3 className="text-xs font-medium text-neutral-200">Context fit</h3>
        <button type="button" onClick={onClose} className="text-[11px] text-neutral-400 hover:underline">Close</button>
      </div>
      {job && <FitJobProgressBlock job={job} progress={progress} position={position} remaining={remaining} onCancel={onCancel} />}
      {!job && <p className="text-[11px] text-neutral-400">Choose Measure to begin.</p>}
      {latest && <FitRecommendation latest={latest} currentContext={currentContext} modelChanged={modelChanged} save={save} />}
    </section>
  );
}
