"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import type { ModelLabTrainingJob, ModelLabTrainingSettings } from "@/wire/modelLab";
import { Pill } from "../ui/Badge";
import { Button, ButtonLink } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon, type IconName } from "../ui/icons";
import { AskBoth } from "./AskBoth";
import type { ComparePreset } from "./compareModel";
import { LossChart } from "./LossChart";
import { elapsedText } from "./modelLabModel";
import { deleteTraining, registerTraining, stopTraining } from "./modelLabApi";
import type { RecipeSetting } from "./recipe";
import { SETTINGS } from "./recipeSettings";
import {
  aboutTime,
  addReading,
  endedWhere,
  failureTitle,
  leftOutText,
  partText,
  secondsLeft,
  settingChanges,
  settingValue,
  stageAbout,
  stageName,
  trailOf,
  type PaceReading,
  type TrailStep,
} from "./runModel";
import { comparePreset, isAddingKept, isJobRunning, notAddedNote, progressFraction, statusText, statusTone, versionsText } from "./trainingModel";

const STATUS_ICON: Record<ModelLabTrainingJob["status"], IconName> = {
  running: "play",
  done: "check",
  failed: "alert",
  stopped: "stop",
  interrupted: "alert",
};

export type RunCardProps = {
  job: ModelLabTrainingJob;
  startOpen: boolean;
  /** Why no question can be asked now, or null when it can. */
  blockedReason: string | null;
  /** The newest state of this job, as an action answered it. */
  onUpdated: (job: ModelLabTrainingJob) => void;
  onDeleted: () => void;
  onCompare: (preset: ComparePreset) => void;
  /** Fills the recipe with this job and the given changes. */
  onReuse: (job: ModelLabTrainingJob, changes: Partial<ModelLabTrainingSettings>) => Promise<void>;
};

/** One run. The one that is going is always open; the others open and close. */
export function RunCard(props: RunCardProps) {
  const { job, startOpen, onDeleted, onReuse } = props;
  const bodyId = useId();
  const [open, setOpen] = useState(startOpen);
  const running = isJobRunning(job);
  const showBody = running || open;
  const facts = [new Date(job.createdUtc).toLocaleDateString(), running ? null : elapsedText(job.elapsedSeconds)].filter(Boolean).join(", ");
  const head = (
    <>
      <span className="lr-name">{job.name}</span>
      <Pill tone={statusTone(job.status)}>
        <Icon name={STATUS_ICON[job.status]} size={13} />
        {statusText(job.status)}
      </Pill>
      <span className="lr-quiet lr-head-facts">
        from {job.baseModel}
        {facts && `, ${facts}`}
      </span>
    </>
  );

  return (
    <li className={cx("lr-card", running && "lr-card-running")}>
      <h3 className="lr-head">
        {running ? (
          <span className="lr-head-line">{head}</span>
        ) : (
          <button type="button" className="lr-head-line" aria-expanded={open} aria-controls={bodyId} onClick={() => setOpen(!open)}>
            {head}
            <Icon name="chevronDown" className={cx("lr-chevron", open && "lr-chevron-open")} />
          </button>
        )}
      </h3>
      <div id={bodyId} className="lr-body" hidden={!showBody}>
        {showBody && (
          <>
            {job.heldReason && <p className="lr-note lr-note-warn">{job.heldReason}</p>}
            {running && (isAddingKept(job) ? <AddingBody job={job} onUpdated={props.onUpdated} /> : <RunningBody job={job} onUpdated={props.onUpdated} />)}
            <NotAdded job={job} onUpdated={props.onUpdated} />
            {job.status === "failed" && <FailedBody job={job} onReuse={(changes) => onReuse(job, changes)} />}
            {(job.status === "stopped" || job.status === "interrupted") && <EndedEarly job={job} />}
            {job.status === "done" && <DoneBody job={job} blockedReason={props.blockedReason} onCompare={props.onCompare} />}
            {!running && <HowItWent job={job} />}
            <TechnicalDetails job={job} />
            {!running && (
              <div className="lr-row lr-foot">
                <BusyButton icon="copy" busyText="Filling in the recipe..." onClick={() => onReuse(job, {})}>
                  Make another like this
                </BusyButton>
                <ConfirmButton
                  icon="trash"
                  label="Delete"
                  busyLabel="Deleting..."
                  question={
                    job.models.length > 0 || (job.notAdded ?? []).length > 0
                      ? `Delete ${job.name}? The models it made are removed from this computer too.`
                      : `Delete ${job.name} from this list?`
                  }
                  onConfirm={async () => {
                    const result = await deleteTraining(job.id);
                    if (!result.ok) return `It could not be deleted. ${result.message}`;
                    onDeleted();
                    return null;
                  }}
                />
              </div>
            )}
          </>
        )}
      </div>
    </li>
  );
}

/* ---- While it runs ---- */

function RunningBody({ job, onUpdated }: { job: ModelLabTrainingJob; onUpdated: (job: ModelLabTrainingJob) => void }) {
  const left = useSecondsLeft(job);
  const part = partText(job.run);
  const fraction = progressFraction(job);
  const elapsed = elapsedText(job.elapsedSeconds);
  const learning = job.stage === "training";
  const history = job.lossHistory ?? [];
  return (
    <div className="lr-stack">
      <div className="lr-stack-s">
        <h4 className="lr-part">{part ?? stageName(job.stage)}</h4>
        <Trail steps={trailOf(job)} />
        <p className="lr-quiet">{stageAbout(job.stage)}</p>
      </div>
      {learning && fraction !== null && (
        <div className="lr-stack-s">
          <div className="lr-progress-text">
            <span>
              Step {job.step} of {job.totalSteps}
            </span>
            {left !== null && <span>{aboutTime(left)} of learning left</span>}
          </div>
          <progress className="lr-bar" max={1} value={fraction} aria-label="Steps of learning done" />
          {left !== null && <p className="lr-quiet">An estimate from the speed so far. Saving and making the file come after the learning.</p>}
        </div>
      )}
      {elapsed && <p className="lr-quiet">Time so far: {elapsed}. You can close this page; it keeps going.</p>}
      <RunNotes job={job} />
      {history.length > 0 ? <LossChart history={history} totalSteps={job.totalSteps} running /> : <LastLoss loss={job.loss} />}
      <StopButton job={job} question="Stop and lose what it learned so far? Your examples and settings stay." onUpdated={onUpdated} />
    </div>
  );
}

/** An ended run whose finished model is on its way into Ollama. */
function AddingBody({ job, onUpdated }: { job: ModelLabTrainingJob; onUpdated: (job: ModelLabTrainingJob) => void }) {
  return (
    <div className="lr-stack">
      <div className="lr-stack-s">
        <h4 className="lr-part">{stageName("registering")}</h4>
        <p className="lr-quiet">{stageAbout("registering")} The file is large, so this can take some minutes. You can close this page; it keeps going.</p>
      </div>
      <StopButton job={job} question="Stop adding it? The finished model is kept." onUpdated={onUpdated} />
    </div>
  );
}

function StopButton({ job, question, onUpdated }: { job: ModelLabTrainingJob; question: string; onUpdated: (job: ModelLabTrainingJob) => void }) {
  return (
    <div className="lr-row">
      <ConfirmButton
        icon="stop"
        label="Stop"
        busyLabel="Stopping..."
        question={question}
        onConfirm={async () => {
          const result = await stopTraining(job.id);
          if (!result.ok) return `It could not be stopped. ${result.message}`;
          onUpdated(result.data);
          return null;
        }}
      />
    </div>
  );
}

/** The learning time left, from the steps seen since this page followed the job. */
function useSecondsLeft(job: ModelLabTrainingJob): number | null {
  const [readings, setReadings] = useState<PaceReading[]>([]);
  const learning = job.stage === "training";
  useEffect(() => {
    if (learning) setReadings((held) => addReading(held, { step: job.step, at: Date.now() }));
  }, [learning, job.step]);
  return learning ? secondsLeft(readings, job.totalSteps) : null;
}

const TRAIL_STATE: Record<TrailStep["state"], string> = { past: "done", now: "now", next: "still to come" };

/** The stages of the active part, in order: done, now and still to come. */
function Trail({ steps }: { steps: TrailStep[] }) {
  return (
    <ol className="lr-trail">
      {steps.map((step) => (
        <li key={step.stage} className={`lr-trail-${step.state}`} aria-current={step.state === "now" ? "step" : undefined}>
          <span className="lr-mark" aria-hidden="true">
            {step.state === "past" && <Icon name="check" size={12} />}
          </span>
          {step.name}
          <span className="lr-sr">, {TRAIL_STATE[step.state]}</span>
        </li>
      ))}
    </ol>
  );
}

/** Things the person should know about how it learned: examples left out, and learning from the full text. */
function RunNotes({ job }: { job: ModelLabTrainingJob }) {
  const leftOut = leftOutText(job);
  return (
    <>
      {job.baselineCached && <p className="lr-quiet">The untouched copy was already there from an earlier run, so it was not made again.</p>}
      {leftOut && <p className="lr-note lr-note-warn">{leftOut}</p>}
      {job.lossWarning && (
        <p className="lr-note lr-note-warn">
          The model learned from the whole text, questions included, not from the answers only. The lab could not tell where the answers
          begin. The result can still be good, but it may also write questions like the ones in your examples.
        </p>
      )}
    </>
  );
}

function LastLoss({ loss }: { loss: number | null }) {
  if (loss === null) return null;
  return (
    <p className="lr-quiet">
      How far off its answers are (loss, lower is closer): <b>{loss.toFixed(2)}</b>
    </p>
  );
}

/* ---- When Ollama did not take the finished model ---- */

/** A finished model that is not in Ollama yet, with the button that adds it. */
function NotAdded({ job, onUpdated }: { job: ModelLabTrainingJob; onUpdated: (job: ModelLabTrainingJob) => void }) {
  const [problem, setProblem] = useState<string | null>(null);
  const note = notAddedNote(job);
  if (note === null) return null;
  const add = async () => {
    setProblem(null);
    const result = await registerTraining(job.id);
    if (result.ok) onUpdated(result.data);
    else setProblem(`It could not be added. ${result.message}`);
  };
  return (
    <div className="lr-stack">
      <div className="lr-note lr-note-warn">
        <h4>{note.title}</h4>
        <p>{note.text}</p>
        <p>Start Ollama on this computer, then add it here. Nothing has to be learned again.</p>
      </div>
      <div className="lr-row">
        <BusyButton variant="primary" busyText="Asking Ollama..." onClick={add}>
          Add to Ollama
        </BusyButton>
      </div>
      {problem && (
        <p className="lr-note lr-note-bad" role="alert">
          {problem}
        </p>
      )}
    </div>
  );
}

/* ---- When it ended early ---- */

function FailedBody({ job, onReuse }: { job: ModelLabTrainingJob; onReuse: (changes: Partial<ModelLabTrainingSettings>) => Promise<void> }) {
  const suggestion = job.suggestion ?? null;
  const changes = suggestion ? settingChanges(job.settings, suggestion.changes) : [];
  return (
    <div className="lr-stack">
      <div className="lr-note lr-note-bad">
        <h4>{failureTitle(job)}</h4>
        {suggestion ? <p>{suggestion.text}</p> : <p>The lab does not know this problem. {job.error ? `The message was: ${job.error}` : "There was no message."}</p>}
        <p>
          {endedWhere(job)} {keptText(job)}
        </p>
        {!suggestion && <p>You can try once more with “Make another like this”. If it ends the same way, the technical details below say more.</p>}
      </div>
      {suggestion && changes.length > 0 && (
        <div className="lr-fix">
          <h4>What to change</h4>
          <ul className="lr-changes">
            {changes.map((change) => (
              <li key={change.setting}>
                <span className="lr-change-name">{change.name}</span>
                <span className="lr-change-values">
                  {change.before !== null && (
                    <>
                      <span className="lr-sr">before: </span>
                      <span className="lr-before">{change.before}</span>
                      <span aria-hidden="true">→</span>
                      <span className="lr-sr">, after: </span>
                    </>
                  )}
                  <b>{change.after}</b>
                </span>
                <span className="lr-quiet lr-change-about">{changeEffect(change.setting, job.settings, suggestion.changes)}</span>
              </li>
            ))}
          </ul>
          <div className="lr-row">
            <BusyButton variant="primary" busyText="Filling in the recipe..." onClick={() => onReuse(suggestion.changes)}>
              Use these settings
            </BusyButton>
            <span className="lr-quiet">This fills in a new recipe. Nothing starts yet.</span>
          </div>
        </div>
      )}
      <MadeSoFar job={job} />
    </div>
  );
}

/** What is still there after a run that ended early. An old run did not keep its settings. */
function keptText(job: ModelLabTrainingJob): string {
  return job.settings ? "Your examples and settings are still there." : "Your examples are still there.";
}

/** What a changed number does, from the shared words for the setting: its "more" or its "less". */
function changeEffect(setting: RecipeSetting, settings: ModelLabTrainingSettings | null | undefined, changes: Partial<ModelLabTrainingSettings>): string {
  const before = settings?.[setting];
  const after = changes[setting];
  if (typeof before === "boolean" && typeof after === "boolean" && before !== after) return after ? SETTINGS[setting].more : SETTINGS[setting].less;
  if (typeof before !== "number" || typeof after !== "number" || (setting === "maxSteps" && (before === 0 || after === 0))) return SETTINGS[setting].about;
  return after > before ? SETTINGS[setting].more : SETTINGS[setting].less;
}

function EndedEarly({ job }: { job: ModelLabTrainingJob }) {
  return (
    <div className="lr-stack">
      <div className="lr-note lr-note-plain">
        <h4>{job.status === "stopped" ? "You stopped this run" : "The lab was restarted during this run"}</h4>
        <p>
          {endedWhere(job)} {notAddedNote(job) === null && "No finished model came out of it."} {keptText(job)}
        </p>
      </div>
      <MadeSoFar job={job} />
    </div>
  );
}

function MadeSoFar({ job }: { job: ModelLabTrainingJob }) {
  if (job.models.length === 0) return null;
  return (
    <p>
      Made before it ended:{" "}
      {job.models.map((model, index) => (
        <span key={model.name}>
          {index > 0 && ", "}
          {model.kind === "baseline" ? "the untouched copy" : "your model"} <code>{model.name}</code>
        </span>
      ))}
      .
    </p>
  );
}

/* ---- When it is done ---- */

function DoneBody({ job, blockedReason, onCompare }: { job: ModelLabTrainingJob; blockedReason: string | null; onCompare: (preset: ComparePreset) => void }) {
  const preset = comparePreset(job);
  const trained = job.models.find((model) => model.kind === "trained");
  if (!trained) return notAddedNote(job) === null ? <p className="lr-note lr-note-plain">This run made no taught model.</p> : null;
  return (
    <div className="lr-stack">
      <RunNotes job={job} />
      <Step title="Did it help?">
        <AskBoth job={job} blockedReason={blockedReason} />
      </Step>
      <Step title="Is it still good at other things?">
        {preset ? (
          <>
            <p className="lr-quiet">
              The benchmark gives both models the same small programming tasks and counts the ones that pass. It takes 20 to 60 minutes for each model.
            </p>
            <div className="lr-row">
              <Button onClick={() => onCompare(preset)}>Set up the benchmark</Button>
            </div>
          </>
        ) : (
          <p className="lr-quiet">
            This run kept no untouched copy, so there is nothing to compare with here. If a copy fits on this computer, keep one next time. You can
            also pick two models yourself under Compare.
          </p>
        )}
      </Step>
      <Step title="Use it">
        <UseIt name={trained.name} toolsSupported={trained.toolsSupported} />
      </Step>
    </div>
  );
}

function Step({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="lr-step" aria-label={title}>
      <h4>{title}</h4>
      {children}
    </section>
  );
}

/** The name of the finished model to copy, and where to put it. */
function UseIt({ name, toolsSupported }: { name: string; toolsSupported: boolean }) {
  const nameRef = useRef<HTMLElement>(null);
  const [copied, setCopied] = useState<"no" | "yes" | "by-hand">("no");
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(name);
      setCopied("yes");
    } catch {
      // Browsers block copying on a page without https, as on another computer of the network: the name is selected instead.
      if (nameRef.current) window.getSelection()?.selectAllChildren(nameRef.current);
      setCopied("by-hand");
    }
  };
  return (
    <>
      <p>Your model is in Ollama on this computer, under this name:</p>
      <div className="lr-row">
        <code ref={nameRef} className="lr-model">
          {name}
        </code>
        <Button size="sm" icon={copied === "yes" ? "check" : "copy"} onClick={copy}>
          {copied === "yes" ? "Copied" : "Copy the name"}
        </Button>
        <span role="status" className={copied === "by-hand" ? "lr-quiet" : "lr-sr"}>
          {copied === "yes" ? "The name is copied." : copied === "by-hand" ? "The name is selected. Press Ctrl+C to copy it." : ""}
        </span>
      </div>
      <p>To work with it, open the chat page, choose Config and then Machines, open this computer, pick Ollama as its engine, put the name in its Model field and save.</p>
      {!toolsSupported && (
        <p className="lr-note lr-note-warn">It cannot use tools. It can chat, but it cannot read files or work on plans.</p>
      )}
      <div className="lr-row">
        <ButtonLink href="/" icon="gear">
          Open the chat page
        </ButtonLink>
      </div>
    </>
  );
}

/* ---- For every run that ended ---- */

/** The loss and the settings of a run that ended, folded away. Nothing for an old job without either. */
function HowItWent({ job }: { job: ModelLabTrainingJob }) {
  const history = job.lossHistory ?? [];
  const settings = job.settings;
  if (history.length === 0 && job.loss === null && !settings) return null;
  return (
    <details className="lr-more">
      <summary>How the learning went</summary>
      <div className="lr-stack">
        {/* A finished run shows these above, where they matter for the result. */}
        {job.status !== "done" && <RunNotes job={job} />}
        {history.length > 0 ? <LossChart history={history} totalSteps={job.totalSteps} running={false} /> : <LastLoss loss={job.loss} />}
        {settings && (
          <dl className="lr-settings">
            {(Object.keys(SETTINGS) as RecipeSetting[]).map((setting) => (
              <div key={setting}>
                <dt>{SETTINGS[setting].name}</dt>
                <dd>{settingValue(setting, settings)}</dd>
              </div>
            ))}
          </dl>
        )}
      </div>
    </details>
  );
}

/** What a specialist or a bug report needs: the messages, the last output, the versions and the log. */
function TechnicalDetails({ job }: { job: ModelLabTrainingJob }) {
  const versions = versionsText(job.versions);
  const tail = job.failureTail ?? [];
  const hasError = job.status === "failed" && job.error !== null;
  if (!versions && !job.logPath && !job.lossWarning && tail.length === 0 && !hasError) return null;
  return (
    <details className="lr-more">
      <summary>Technical details</summary>
      <div className="lr-stack">
        {hasError && <p className="lr-raw">{job.error}</p>}
        {job.lossWarning && <p className="lr-raw">{job.lossWarning}</p>}
        {tail.length > 0 && (
          <pre className="lr-output" tabIndex={0} aria-label="The last lines of the output">
            {tail.join("\n")}
          </pre>
        )}
        {versions && <p className="lr-quiet lr-raw">Versions: {versions}</p>}
        {job.logPath && <p className="lr-quiet lr-raw">Log: {job.logPath}</p>}
      </div>
    </details>
  );
}

/* ---- Buttons ---- */

/** A button that says what it is doing until its action is over. */
function BusyButton({
  onClick,
  busyText,
  icon,
  variant,
  children,
}: {
  onClick: () => Promise<void>;
  busyText: string;
  icon?: IconName;
  variant?: "primary";
  children: ReactNode;
}) {
  const [busy, setBusy] = useState(false);
  const run = async () => {
    setBusy(true);
    await onClick();
    setBusy(false);
  };
  return (
    <Button icon={icon} variant={variant} disabled={busy} onClick={run}>
      {busy ? busyText : children}
    </Button>
  );
}

/** A button that asks first. `onConfirm` answers with a message when it failed, or null. */
function ConfirmButton({
  icon,
  label,
  busyLabel,
  question,
  onConfirm,
}: {
  icon: IconName;
  label: string;
  busyLabel: string;
  question: string;
  onConfirm: () => Promise<string | null>;
}) {
  const [state, setState] = useState<"idle" | "asking" | "busy">("idle");
  const [problem, setProblem] = useState<string | null>(null);
  // After "Keep it" the focus goes back to the button that was pressed.
  const [returned, setReturned] = useState(false);

  const confirm = async () => {
    setState("busy");
    const message = await onConfirm();
    // After a success this stays busy until the card goes or changes: a run that was asked to stop takes a moment to end.
    if (message === null) return;
    setProblem(message);
    setState("idle");
  };

  if (state === "idle") {
    return (
      <>
        <Button
          icon={icon}
          autoFocus={returned}
          onClick={() => {
            setProblem(null);
            setState("asking");
          }}
        >
          {label}
        </Button>
        {problem && (
          <p className="lr-note lr-note-bad lr-wide" role="alert">
            {problem}
          </p>
        )}
      </>
    );
  }
  return (
    <div className="lr-note lr-note-warn lr-wide" role="group" aria-label={question}>
      <p>{question}</p>
      <div className="lr-row">
        <Button variant="danger" disabled={state === "busy"} onClick={confirm}>
          {state === "busy" ? busyLabel : label}
        </Button>
        <Button
          autoFocus
          disabled={state === "busy"}
          onClick={() => {
            setReturned(true);
            setState("idle");
          }}
        >
          {label === "Stop" ? "Keep going" : "Keep it"}
        </Button>
      </div>
    </div>
  );
}
