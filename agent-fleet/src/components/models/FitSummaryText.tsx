import type { FitLatestResult } from "@/wire/models";
import { fitStaleReason, formatFitLine } from "./fitPresentation";

/** The one-line result of the last measurement, with notes beneath for a stale result, a changed model, or an error. */
export function FitSummaryText({
  latest,
  workLine,
  modelChanged,
  unavailableReason,
  loadError,
}: {
  latest: FitLatestResult | null;
  workLine: string;
  modelChanged: boolean;
  unavailableReason: string | null;
  loadError: string | null;
}) {
  const staleReason = fitStaleReason(latest);
  return (
    <div className="min-w-0">
      <p className="text-[11px] text-neutral-200">{formatFitLine(latest)}</p>
      <p className="text-[10px] text-neutral-500">Speed only, not coding skill.</p>
      <p className="text-[11px] text-neutral-300">{workLine}</p>
      {staleReason && <p className="text-[11px] text-amber-200">{staleReason}</p>}
      {modelChanged && !staleReason && <p className="text-[11px] text-amber-200">The model changed since this was measured.</p>}
      {unavailableReason && <p className="text-[11px] text-neutral-400">{unavailableReason}</p>}
      {loadError && <p className="text-[11px] text-red-300">{loadError}</p>}
    </div>
  );
}
