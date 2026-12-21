"use client";

import { useEffect, useState } from "react";
import type { ModelLabRuntimeCheck, ModelLabRuntimeUpdate, ModelLabTrainingRuntime } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { Pill } from "../ui/Badge";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { elapsedText } from "./modelLabModel";
import { checkRuntime, readRuntimeUpdate, rollbackRuntime, startRuntimeUpdate, stopRuntimeUpdate } from "./modelLabApi";
import {
  canRollBack,
  canStartUpdate,
  checkText,
  environmentText,
  isUpdateRunning,
  updateHeadline,
  updateLabel,
  updateTone,
} from "./runtimeModel";

/** How often a running update is read again. */
const POLL_MS = 2000;

/**
 * The training engine card: the environment in use, a check for newer releases, an update to them with its progress, and a
 * rollback to the earlier environment. Nothing asks PyPI on its own; a check is the person's click. A running update is followed
 * by id on a timer, and when it ends the training page is asked to read the environment again (onChanged).
 */
export function TrainingEngine({
  runtime,
  busyReason,
  onChanged,
}: {
  runtime: ModelLabTrainingRuntime | null | undefined;
  busyReason: string | null;
  onChanged: () => void;
}) {
  const [check, setCheck] = useState<ModelLabRuntimeCheck | null>(null);
  const [checking, setChecking] = useState(false);
  const [checkError, setCheckError] = useState<string | null>(null);
  const [update, setUpdate] = useState<ModelLabRuntimeUpdate | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [acting, setActing] = useState(false);
  const [note, setNote] = useState<string | null>(null);

  const running = isUpdateRunning(update);

  // The latest update is read when the card opens, so an update that is still running shows after a reload of the page.
  useEffect(() => {
    let current = true;
    void readRuntimeUpdate().then((result) => {
      if (current && result.ok) setUpdate(result.data);
    });
    return () => {
      current = false;
    };
  }, []);

  useChainedPolling(
    async () => {
      if (!running) return;
      const result = await readRuntimeUpdate();
      if (!result.ok) return POLL_MS;
      setUpdate((held) => shareEqual(held, result.data));
      if (isUpdateRunning(result.data)) return POLL_MS;
      if (result.data?.status === "done") onChanged();
    },
    [running],
    { pauseWhenHidden: true },
  );

  const onCheck = async () => {
    setChecking(true);
    setCheckError(null);
    setNote(null);
    const result = await checkRuntime();
    setChecking(false);
    if (result.ok) setCheck(result.data);
    else setCheckError(result.message);
  };

  const onStart = async () => {
    if (!check) return;
    setActing(true);
    setActionError(null);
    setNote(null);
    const result = await startRuntimeUpdate(check.available);
    setActing(false);
    if (result.ok) setUpdate(result.data);
    else setActionError(result.message);
  };

  const onStop = async () => {
    setActing(true);
    setActionError(null);
    const result = await stopRuntimeUpdate();
    setActing(false);
    if (result.ok) setUpdate(result.data);
    else setActionError(result.message);
  };

  const onRollback = async () => {
    setActing(true);
    setActionError(null);
    setNote(null);
    const result = await rollbackRuntime();
    setActing(false);
    if (!result.ok) {
      setActionError(result.message);
      return;
    }
    setNote(`Now using ${result.data.version}.`);
    setCheck(null);
    onChanged();
  };

  const busy = acting || checking;
  const hint = busyReason ?? (running ? "An update is running." : null);

  return (
    <section className="ml-make" aria-labelledby="ml-engine-title">
      <h2 id="ml-engine-title" className="ml-h2">
        Training engine
      </h2>
      <p className="ml-note">{environmentText(runtime)}</p>
      {hint && <p className="ml-note">{hint}</p>}

      <div className="ml-actions">
        <Button size="sm" onClick={onCheck} disabled={busy || running}>
          {checking ? "Checking..." : "Check for updates"}
        </Button>
        {check?.updateAvailable && (
          <Button size="sm" variant="primary" onClick={onStart} disabled={busy || !canStartUpdate(check, busyReason, running)}>
            {updateLabel(check)}
          </Button>
        )}
        {runtime?.previousVersion && (
          <Button size="sm" onClick={onRollback} disabled={busy || !canRollBack(runtime, busyReason, running)}>
            Roll back to {runtime.previousVersion}
          </Button>
        )}
      </div>

      {check && <p className="ml-note">{checkText(check)}</p>}
      {checkError && (
        <div className="ml-notice ml-notice-error" role="alert">
          <p>{checkError}</p>
        </div>
      )}
      {actionError && (
        <div className="ml-notice ml-notice-error" role="alert">
          <p>{actionError}</p>
        </div>
      )}
      {note && <p className="ml-note">{note}</p>}

      {update && <UpdateProgress update={update} stopping={acting} onStop={onStop} />}
    </section>
  );
}

/** One update: its headline, how long it has run, and on a stop or a failure the message and the last output lines. */
function UpdateProgress({ update, stopping, onStop }: { update: ModelLabRuntimeUpdate; stopping: boolean; onStop: () => void }) {
  const running = update.status === "running";
  const elapsed = elapsedText(update.elapsedSeconds);
  return (
    <div className="ml-train-progress" aria-live="polite">
      <p className="ml-train-stage">
        <Pill tone={updateTone(update.status)}>{update.status === "running" ? "running" : update.status}</Pill> {updateHeadline(update)}
        {elapsed && ` (${elapsed})`}
      </p>
      {running && (
        <div className="ml-actions">
          <Button size="sm" onClick={onStop} disabled={stopping || update.stage === "switching"}>
            Stop
          </Button>
        </div>
      )}
      {!running && update.error && (
        <div className="ml-notice ml-notice-error" role="alert">
          <p>{update.error}</p>
        </div>
      )}
      {!running && update.failureTail.length > 0 && (
        <pre className="ml-output" aria-label={`The last lines of the update to ${update.unslothVersion}`}>
          {update.failureTail.join("\n")}
        </pre>
      )}
    </div>
  );
}
