"use client";

import { useState } from "react";
import type { ModelLabTrainingJob } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { Pill } from "../ui/Badge";
import type { ComparePreset } from "./compareModel";
import { elapsedText, toolsBadge } from "./modelLabModel";
import { deleteTraining, stopTraining } from "./modelLabApi";
import type { Load } from "./useLoad";
import {
  comparePreset,
  isJobRunning,
  lossText,
  modelKindText,
  progressFraction,
  stageText,
  statusText,
  statusTone,
  stepText,
  versionsText,
} from "./trainingModel";

/** The training jobs, newest first: a loading, failed or empty state, or one card per job. */
export function TrainingJobs({
  load,
  onRetry,
  onChanged,
  onCompare,
}: {
  load: Load<ModelLabTrainingJob[]>;
  onRetry: () => void;
  onChanged: () => void;
  onCompare: (preset: ComparePreset) => void;
}) {
  if (load.status === "loading") return <p className="ml-note">Loading training runs...</p>;
  if (load.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the training runs. {load.message}</p>
        <Button size="sm" onClick={onRetry}>
          Try again
        </Button>
      </div>
    );
  }
  if (load.data.length === 0) return <p className="ml-note">No training runs yet. Start one on the left.</p>;

  return (
    <ul className="ml-variant-list" aria-label="Training runs">
      {load.data.map((job) => (
        <JobCard key={job.id} job={job} onChanged={onChanged} onCompare={onCompare} />
      ))}
    </ul>
  );
}

/** One job: its status, its progress while it runs or its models when it has ended, and its actions. */
function JobCard({
  job,
  onChanged,
  onCompare,
}: {
  job: ModelLabTrainingJob;
  onChanged: () => void;
  onCompare: (preset: ComparePreset) => void;
}) {
  const [stopping, setStopping] = useState(false);
  const [stopError, setStopError] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [deleteError, setDeleteError] = useState<string | null>(null);

  const running = isJobRunning(job);
  const fraction = progressFraction(job);
  const preset = comparePreset(job);
  const elapsed = elapsedText(job.elapsedSeconds);
  const versions = versionsText(job.versions);

  const stop = async () => {
    setStopping(true);
    setStopError(null);
    const result = await stopTraining(job.id);
    setStopping(false);
    if (!result.ok) {
      setStopError(result.message);
      return;
    }
    onChanged();
  };

  const remove = async () => {
    setDeleting(true);
    setDeleteError(null);
    const result = await deleteTraining(job.id);
    setDeleting(false);
    if (!result.ok) {
      setDeleteError(`Could not delete ${job.name}. ${result.message}`);
      return;
    }
    setConfirming(false);
    onChanged();
  };

  return (
    <li className="ml-variant">
      <div className="ml-variant-head">
        <code className="ml-variant-name">{job.name}</code>
        <Pill tone={statusTone(job.status)}>{statusText(job.status)}</Pill>
      </div>
      <p className="ml-variant-from">
        From {job.baseModel}
        {job.createdUtc && ` · ${new Date(job.createdUtc).toLocaleDateString()}`}
      </p>
      {versions && <p className="ml-note">Versions: {versions}</p>}
      {job.baselineCached && <p className="ml-note">The untrained baseline came from the cache.</p>}

      {running && (
        <div className="ml-train-progress">
          <p className="ml-train-stage" role="status">
            {stageText(job.stage)}
            {job.totalSteps > 0 || job.step > 0 ? `, ${stepText(job)}` : ""}
          </p>
          {fraction === null ? (
            <progress aria-label={`Progress of ${job.name}`} />
          ) : (
            <progress max={1} value={fraction} aria-label={`Progress of ${job.name}`} />
          )}
          <p className="ml-note">
            {lossText(job.loss)}
            {elapsed && `. Elapsed ${elapsed}`}
          </p>
          <div className="ml-actions">
            <Button size="sm" onClick={stop} disabled={stopping}>
              {stopping ? "Stopping..." : "Stop"}
            </Button>
          </div>
          {stopError && (
            <p className="ml-notice ml-notice-error" role="alert">
              {stopError}
            </p>
          )}
        </div>
      )}

      {job.status === "failed" && (
        <p className="ml-notice ml-notice-error" role="alert">
          {job.error ?? "The training failed."}
        </p>
      )}
      {job.status === "failed" && job.failureTail && job.failureTail.length > 0 && (
        <pre className="ml-output" aria-label={`The last lines of ${job.name}`}>
          {job.failureTail.join("\n")}
        </pre>
      )}
      {job.status === "failed" && job.logPath && <p className="ml-note">Log: {job.logPath}</p>}
      {job.status === "interrupted" && <p className="ml-note">The backend restarted before this run finished. Delete it or start it again.</p>}
      {job.status === "stopped" && <p className="ml-note">Stopped on request. The models made so far are kept.</p>}

      {job.models.length > 0 && (
        <ul className="ml-train-models" aria-label={`Models made by ${job.name}`}>
          {job.models.map((model) => {
            const tools = toolsBadge(model.toolsSupported);
            return (
              <li key={`${model.kind}-${model.name}`} className="ml-train-model">
                <span className="ml-note">{modelKindText(model.kind)}</span>
                <code className="ml-variant-name">{model.name}</code>
                <Pill tone={tools.tone}>{tools.text}</Pill>
              </li>
            );
          })}
        </ul>
      )}

      {preset && (
        <div className="ml-actions">
          <Button size="sm" variant="primary" onClick={() => onCompare(preset)}>
            Compare with the baseline
          </Button>
        </div>
      )}

      {!running && (confirming ? (
        <div className="ml-confirm" role="group" aria-label={`Confirm delete of ${job.name}`}>
          <p>Delete {job.name}? The models it made are removed from the machine.</p>
          <div className="ml-actions">
            <Button size="sm" variant="danger" disabled={deleting} onClick={remove}>
              {deleting ? "Deleting..." : "Delete"}
            </Button>
            <Button size="sm" variant="ghost" disabled={deleting} onClick={() => setConfirming(false)}>
              Cancel
            </Button>
          </div>
        </div>
      ) : (
        <div className="ml-actions">
          <Button size="sm" variant="ghost" icon="trash" aria-label={`Delete ${job.name}`} onClick={() => setConfirming(true)}>
            Delete
          </Button>
        </div>
      ))}
      {deleteError && (
        <p className="ml-notice ml-notice-error" role="alert">
          {deleteError}
        </p>
      )}
    </li>
  );
}
