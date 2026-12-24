"use client";

import { useEffect, useId, useState } from "react";
import type { ModelLabReadiness, ModelLabTrainingEnvironment, ModelLabTrainingJob, ModelLabTrainingRequest } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";
import { FACTS_NOTE, fitText, gbText, minutesText, problemList, startBlock, type ReadyState, type RoomFix } from "./labMakeModel";
import { readReadiness, startTraining } from "./modelLabApi";
import type { Estimate, Recipe } from "./recipe";

/** How long the recipe must stay the same before the checks are asked, so that a dragged slider asks once. */
const SETTLE_MS = 600;
/** An answer that takes longer than this counts as none, so that Start is never held back for good. */
const PATIENCE_MS = 20_000;

/**
 * The last step in every view: does it fit, is everything in order, and Start. The checks are the ones the server makes at
 * the start. When it cannot answer them (an older backend), nothing is said about them and the start itself decides.
 */
export function StartPanel({
  recipe,
  request,
  problems,
  estimate,
  room,
  environment,
  busyReason,
  learning,
  open,
  onFix,
  onStarted,
  onShowRun,
}: {
  recipe: Recipe;
  /** The request for the recipe, or null while something in it is missing or wrong. */
  request: ModelLabTrainingRequest | null;
  problems: Partial<Record<string, string>>;
  estimate: Estimate | null;
  /** Changes that would make room on the graphics card. */
  room: RoomFix[];
  environment: ModelLabTrainingEnvironment;
  busyReason: string | null;
  /** Whether a job is running now. */
  learning: boolean;
  /** Whether the person can see this part of the page; nothing is asked while they cannot. */
  open: boolean;
  onFix: (patch: Partial<Recipe>) => void;
  onStarted: (job: ModelLabTrainingJob) => void;
  onShowRun: () => void;
}) {
  const ids = useId();
  const { ready, checkAgain } = useReadiness(open && !learning ? request : null, busyReason !== null, environment.ready);
  const [starting, setStarting] = useState(false);
  const [refused, setRefused] = useState<string | null>(null);
  const block = startBlock({ learning, busyReason, environment, problems, ready });

  // A refusal belongs to the recipe it was given for.
  useEffect(() => setRefused(null), [request && JSON.stringify(request)]);

  const start = async () => {
    if (request === null) return;
    setStarting(true);
    setRefused(null);
    const result = await startTraining(request);
    setStarting(false);
    if (result.ok) {
      onStarted(result.data);
      return;
    }
    setRefused(result.message);
    checkAgain();
  };

  const readiness = ready.status === "known" ? ready.readiness : ready.status === "checking" ? ready.last : null;
  const missing = problemList(problems);
  const fit = fitText(estimate);

  return (
    <section className="lb-card lb-start" aria-labelledby={`${ids}-title`}>
      <h2 id={`${ids}-title`} className="lb-h2">
        Ready to start?
      </h2>

      {learning ? (
        <div className="lb-note">
          <p>
            <strong>A model is being made.</strong> Changes here are for the next one.
          </p>
          <Button onClick={onShowRun} className="lb-btn">
            See how it is going
          </Button>
        </div>
      ) : (
        <>
          <FitLine estimate={estimate} />
          {(estimate?.verdict === "tight" || estimate?.verdict === "too-big") && (
            <div className={cx("lb-note", estimate.verdict === "too-big" ? "lb-note-bad" : "lb-note-warn")}>
              <p>{fit.long}</p>
              {room.length > 0 ? (
                <>
                  <p>One of these makes room:</p>
                  <div className="lb-fixes">
                    {room.map((fix) => (
                      <Button key={fix.label} onClick={() => onFix(fix.patch)} className="lb-btn lb-btn-wrap">
                        {fix.label} <span className="lb-mu">({gbText(fix.totalGb)})</span>
                      </Button>
                    ))}
                  </div>
                </>
              ) : (
                <p>Pick a smaller model.</p>
              )}
            </div>
          )}
          {estimate?.warnings.map((warning) => (
            <p key={warning} className="lb-note lb-note-warn">
              {warning}
            </p>
          ))}
          {recipe.goal === "facts" && <p className="lb-note lb-note-warn">{FACTS_NOTE}</p>}

          {missing.length > 0 && (
            <ul className="lb-checks" aria-label="To finish in the recipe">
              {missing.map((text) => (
                <CheckRow key={text} ok={false} text={text} fix={null} />
              ))}
            </ul>
          )}
          {readiness && <Checks readiness={readiness} checking={ready.status === "checking"} />}
          {ready.status === "known" && !ready.readiness.ready && (
            <Button onClick={checkAgain} icon="refresh" className="lb-btn lb-self-start">
              Check again
            </Button>
          )}
        </>
      )}

      <div className="lb-go">
        <Button
          variant="primary"
          className="lb-btn lb-btn-start"
          disabled={starting || block !== null}
          aria-describedby={block !== null ? `${ids}-why` : undefined}
          onClick={start}
        >
          {starting ? "Starting..." : "Start learning"}
        </Button>
        {!starting && block !== null && (
          <p id={`${ids}-why`} className="lb-sm lb-mu">
            {block}
          </p>
        )}
      </div>
      {refused !== null && (
        <p className="lb-note lb-note-bad" role="alert">
          {refused}
        </p>
      )}
      <p className="lb-sm lb-mu">Learning uses the whole graphics card of this computer until it is done or stopped. Other models here wait or are slow meanwhile.</p>
    </section>
  );
}

/** The verdict, the time and the disk room in one line. */
function FitLine({ estimate }: { estimate: Estimate | null }) {
  const fit = fitText(estimate);
  return (
    <div className="lb-row">
      <span className={cx("lb-tag", fit.tone !== "plain" && `lb-tag-${fit.tone}`)}>{fit.short}</span>
      {estimate && (
        <span className="lb-sm">
          {minutesText(estimate.minutes)}, {gbText(estimate.diskGb)} on the disk <span className="lb-mu">(estimates)</span>
        </span>
      )}
    </div>
  );
}

function Checks({ readiness, checking }: { readiness: ModelLabReadiness; checking: boolean }) {
  return (
    <ul className={cx("lb-checks", checking && "lb-checks-old")} aria-label="Ready checks" aria-busy={checking}>
      {readiness.checks.map((check) => (
        <CheckRow key={check.id} ok={check.ok} text={check.text} fix={check.ok ? null : check.fix} />
      ))}
    </ul>
  );
}

function CheckRow({ ok, text, fix }: { ok: boolean; text: string; fix: string | null }) {
  return (
    <li className={ok ? "lb-check-ok" : "lb-check-bad"}>
      <Icon name={ok ? "checkCircle" : "crossCircle"} size={18} />
      <div>
        <span className="lb-sr">{ok ? "In order: " : "Needs attention: "}</span>
        {text}
        {fix && <p className="lb-sm lb-mu">{fix}</p>}
      </div>
    </li>
  );
}

/** Asks the ready checks once the request has settled, and again when the lab gets busy or free or the engine changes. */
function useReadiness(request: ModelLabTrainingRequest | null, busy: boolean, engineReady: boolean): { ready: ReadyState; checkAgain: () => void } {
  const [ready, setReady] = useState<ReadyState>({ status: "idle" });
  const [attempt, setAttempt] = useState(0);
  const body = request === null ? null : JSON.stringify(request);

  useEffect(() => {
    if (body === null) {
      setReady({ status: "idle" });
      return;
    }
    // A backend that did not answer the last time is not waited for: Start stays on while it is asked again.
    setReady((held) =>
      held.status === "unknown" ? held : { status: "checking", last: held.status === "known" ? held.readiness : held.status === "checking" ? held.last : null },
    );
    let current = true;
    const finish = (next: ReadyState) => {
      if (current) setReady(next);
    };
    const patience = setTimeout(() => finish({ status: "unknown" }), SETTLE_MS + PATIENCE_MS);
    const settle = setTimeout(async () => {
      const result = await readReadiness(JSON.parse(body) as ModelLabTrainingRequest);
      clearTimeout(patience);
      finish(result.ok ? { status: "known", readiness: result.data } : { status: "unknown" });
    }, SETTLE_MS);
    return () => {
      current = false;
      clearTimeout(settle);
      clearTimeout(patience);
    };
  }, [body, attempt, busy, engineReady]);

  return { ready, checkAgain: () => setAttempt((count) => count + 1) };
}
