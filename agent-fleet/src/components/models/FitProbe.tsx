"use client";

import { FitConfirmBox } from "./FitConfirmBox";
import { FitMeasureSection } from "./FitMeasureSection";
import { FitSummaryText } from "./FitSummaryText";
import { fitModelChanged, fitUnavailableReason, type FitNode } from "./fitProbeModel";
import { useFitJob } from "./useFitJob";
import { useFitLatest } from "./useFitLatest";
import { useFitSave } from "./useFitSave";
import { useFitStart } from "./useFitStart";
import { useFitWork } from "./useFitWork";
import { formatFitWorkLine } from "./workPresentation";

/** The context-size check for one machine's model: its summary, the Measure button, and the measurement panel when it is open. */
export function FitProbe({
  node,
  version,
  defaultContextLength,
  fallbackNodeName,
  open,
  measureSignal,
  onOpenChange,
  onContextSaved,
  onReload,
}: {
  node: FitNode;
  version: string;
  defaultContextLength: number;
  fallbackNodeName: string | null;
  open: boolean;
  measureSignal: number;
  onOpenChange: (open: boolean) => void;
  onContextSaved: (contextLength: number, version: string) => void;
  onReload: () => void;
}) {
  const { latest, loadError, setLoadError, loadLatest } = useFitLatest(node.name);
  const { work, workError } = useFitWork();
  const { job, setJobId, refreshJob, cancel } = useFitJob({ nodeName: node.name, loadLatest, setLoadError });
  const unavailableReason = fitUnavailableReason(node);
  const measure = useFitStart({
    nodeName: node.name,
    isHub: node.name === "hub",
    unavailableReason,
    measureSignal,
    onOpenChange,
    setJobId,
    refreshJob,
    setLoadError,
  });
  const save = useFitSave({ nodeName: node.name, model: node.model, version, latest, onContextSaved, onReload });
  const modelChanged = fitModelChanged(latest, node.model);

  return (
    <div className="mt-2 border-t border-neutral-700 pt-2 space-y-1.5">
      <div className="flex items-start justify-between gap-3">
        <FitSummaryText
          latest={latest}
          workLine={formatFitWorkLine(work, workError, node.name, node.model, fallbackNodeName)}
          modelChanged={modelChanged}
          unavailableReason={unavailableReason}
          loadError={loadError}
        />
        {unavailableReason ? null : (
          <button type="button" onClick={measure.requestMeasure} disabled={measure.starting} className="shrink-0 text-[11px] text-sky-300 hover:underline disabled:opacity-50">
            {measure.starting ? "Starting measurement" : latest?.stale ? "Measure again" : "Measure"}
          </button>
        )}
      </div>
      {measure.startError && <p className="text-[11px] text-red-300">{measure.startError}</p>}
      {measure.confirming && (
        <FitConfirmBox
          model={node.model}
          starting={measure.starting}
          onConfirm={() => void measure.start(true)}
          onDismiss={() => measure.setConfirming(false)}
        />
      )}
      {open && (
        <FitMeasureSection
          job={job}
          latest={latest}
          currentContext={node.contextLength ?? defaultContextLength}
          modelChanged={modelChanged}
          save={save}
          onClose={() => onOpenChange(false)}
          onCancel={cancel}
        />
      )}
    </div>
  );
}
