"use client";

import { useEffect, useRef, useState } from "react";
import type { ModelLabTrainingJob, ModelLabTrainingSettings } from "@/wire/modelLab";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { Button } from "../ui/Button";
import type { ComparePreset } from "./compareModel";
import "./labRuns.css";
import { listTrainingBases, listTrainingJobs, readTrainingJob } from "./modelLabApi";
import type { ActiveRun, Recipe } from "./recipe";
import { RunCard } from "./RunCard";
import { partText, reuseRecipe, stageName } from "./runModel";
import { isJobRunning, statusText } from "./trainingModel";
import { useLoad } from "./useLoad";

/** The run a recipe was filled in from, and whether it was filled in with suggested changes. */
export type ReuseSource = { name: string; changed: boolean };

/** How often the running job is read again. */
const POLL_MS = 3000;

/**
 * The runs, newest first, and what came out of them. While one runs, that one job is read again on a timer; the whole list is
 * read again when it ends, when a new one was started (`startedId`) and when one was deleted.
 */
export function LabRuns({
  startedId,
  onActive,
  onCompare,
  onReuse,
}: {
  startedId: string | null;
  onActive: (active: ActiveRun | null) => void;
  onCompare: (preset: ComparePreset) => void;
  onReuse: (patch: Partial<Recipe>, from: ReuseSource) => void;
}) {
  const { load, retry } = useLoad<ModelLabTrainingJob[], null>(null, () => listTrainingJobs(), { keepData: true });
  // The newest read of the running job, laid over the list by id.
  const [live, setLive] = useState<ModelLabTrainingJob | null>(null);
  const [unreachable, setUnreachable] = useState(false);
  const titleRef = useRef<HTMLHeadingElement>(null);

  const jobs = load.status === "ready" ? newestFirst(load.data.map((job) => (job.id === live?.id ? live : job))) : [];
  const running = jobs.find(isJobRunning) ?? null;

  // The first read is the one of useLoad; only a job started after that needs another.
  const listedFor = useRef(startedId);
  useEffect(() => {
    if (listedFor.current === startedId) return;
    listedFor.current = startedId;
    if (startedId !== null) retry();
  }, [startedId, retry]);

  const runningId = running?.id ?? null;
  useChainedPolling(
    async (isCurrent) => {
      if (runningId === null) return;
      const job = await readRunning(runningId);
      if (!isCurrent()) return;
      setUnreachable(job === "unreachable");
      if (job === "unreachable") return POLL_MS;
      if (job !== "gone") {
        setLive((held) => shareEqual(held, job));
        if (isJobRunning(job)) return POLL_MS;
      }
      retry();
    },
    [runningId],
    { pauseWhenHidden: true },
  );

  useActiveRun(running, onActive);

  const reuse = async (job: ModelLabTrainingJob, changes: Partial<ModelLabTrainingSettings>) => {
    const bases = await listTrainingBases();
    // Without the list the base counts as typed in, which works for a listed one too.
    const listed = bases.ok ? bases.data.bases.map((base) => base.id) : [];
    onReuse(reuseRecipe(job, listed, jobs.map((entry) => entry.name), changes), { name: job.name, changed: Object.keys(changes).length > 0 });
  };

  return (
    <section className="lr-runs" aria-labelledby="lr-title">
      <h2 id="lr-title" ref={titleRef} tabIndex={-1} className="lr-title">
        Runs and results
      </h2>
      <p className="lr-sr" role="status">
        {announcement(jobs, live, running)}
      </p>
      {unreachable && running && <p className="lr-note lr-note-warn">The lab does not answer. The run may still be going. Trying again...</p>}
      {load.status === "loading" && <p className="lr-quiet">Loading the runs...</p>}
      {load.status === "error" && (
        <div className="lr-note lr-note-bad" role="alert">
          <p>The runs could not be loaded. {load.message}</p>
          <Button size="sm" onClick={retry}>
            Try again
          </Button>
        </div>
      )}
      {load.status === "ready" && jobs.length === 0 && (
        <div className="lr-empty">
          <p>
            <b>No runs yet.</b>
          </p>
          <p className="lr-quiet">Start teaching a model, and you can follow it here. When it is done, you can test here whether it helped.</p>
        </div>
      )}
      {jobs.length > 0 && (
        <ul className="lr-list">
          {jobs.map((job, index) => (
            <RunCard
              key={job.id}
              job={job}
              startOpen={index === 0 || isJobRunning(job) || job.id === startedId}
              blockedReason={running ? "A model is learning now. You can ask when that has ended." : null}
              onUpdated={(updated) => {
                setLive(updated);
                titleRef.current?.focus({ preventScroll: true });
                retry();
              }}
              onDeleted={() => {
                titleRef.current?.focus();
                retry();
              }}
              onCompare={onCompare}
              onReuse={reuse}
            />
          ))}
        </ul>
      )}
    </section>
  );
}

/** Reads the running job, through the list on an older backend that has no route for one job. */
async function readRunning(id: string): Promise<ModelLabTrainingJob | "gone" | "unreachable"> {
  const one = await readTrainingJob(id);
  if (one.ok) return one.data;
  const all = await listTrainingJobs();
  if (!all.ok) return "unreachable";
  return all.data.find((job) => job.id === id) ?? "gone";
}

function newestFirst(jobs: ModelLabTrainingJob[]): ModelLabTrainingJob[] {
  return [...jobs].sort((a, b) => b.createdUtc.localeCompare(a.createdUtc));
}

/** What a screen reader hears by itself: a new part or stage, and the end. Not the steps, which change every few seconds. */
function announcement(jobs: ModelLabTrainingJob[], live: ModelLabTrainingJob | null, running: ModelLabTrainingJob | null): string {
  if (running) return [running.name, partText(running.run), stageName(running.stage)].filter(Boolean).join(". ");
  const ended = live && jobs.find((job) => job.id === live.id);
  return ended ? `${ended.name}: ${statusText(ended.status)}` : "";
}

/** Tells the page which stage and part are going, and null when nothing runs. Only a change is told. */
function useActiveRun(running: ModelLabTrainingJob | null, onActive: (active: ActiveRun | null) => void) {
  const tell = useRef(onActive);
  useEffect(() => {
    tell.current = onActive;
  });
  const job = useRef(running);
  job.current = running;
  const id = running?.id ?? null;
  const stage = running?.stage ?? null;
  const kind = running?.run?.kind ?? null;
  const number = running?.run?.number ?? 0;
  const count = running?.run?.count ?? 0;
  useEffect(() => {
    const making = job.current;
    tell.current(
      stage === null || making === null
        ? null
        : { stage, run: kind === null ? null : { kind, number, count }, baseModel: making.baseModel, settings: making.settings ?? null },
    );
  }, [id, stage, kind, number, count]);
}
