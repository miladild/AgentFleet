import type { FitLatestResult } from "@/wire/models";
import { formatFitSize } from "./fitPresentation";
import type { FitSave } from "./useFitSave";

/** The suggested context size for a model, with the button that saves it and a note on how the measurement was made. */
export function FitRecommendation({
  latest,
  currentContext,
  modelChanged,
  save,
}: {
  latest: FitLatestResult;
  currentContext: number;
  modelChanged: boolean;
  save: FitSave;
}) {
  const recommended = latest.recommendation.context ?? null;
  return (
    <div className="text-[11px] text-neutral-300 space-y-1">
      {recommended !== null && <p>Suggest {formatFitSize(recommended)} (now {formatFitSize(currentContext)}).</p>}
      {modelChanged && <p>The suggestion is hidden because the edited model differs from the measured model.</p>}
      {recommended !== null && !latest.stale && !modelChanged && recommended !== currentContext && (
        <button type="button" onClick={() => void save.saveRecommendation()} disabled={save.saving} className="text-sky-300 hover:underline disabled:opacity-50">
          {save.saving ? "Saving context" : `Use ${formatFitSize(recommended)} and save`}
        </button>
      )}
      {save.saveError && <p className="text-red-300">{save.saveError}</p>}
      {save.saveConflict && <button type="button" onClick={save.reload} className="text-sky-300 hover:underline">Reload</button>}
      <details className="text-[10px] text-neutral-400">
        <summary className="cursor-pointer text-sky-300">How this was measured</summary>
        <p className="mt-1">The model was loaded at each tested context size, asked for a short reply, and unloaded again. This measures speed only, not coding skill. The results are saved on this computer.</p>
      </details>
    </div>
  );
}
