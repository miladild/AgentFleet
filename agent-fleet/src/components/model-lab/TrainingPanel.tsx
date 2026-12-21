"use client";

import { useState } from "react";
import type { ModelLabDataset, ModelLabTrainingBases, ModelLabTrainingJob } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import type { ComparePreset } from "./compareModel";
import { TrainingEngine } from "./TrainingEngine";
import { TrainingJobs } from "./TrainingJobs";
import {
  JOB_NAME_LIMIT,
  LIMITS,
  buildTrainingRequest,
  defaultForm,
  isJobRunning,
  trainingProblems,
  type TrainingField,
  type TrainingForm,
} from "./trainingModel";
import { listDatasets, listTrainingBases, listTrainingJobs, readTrainingJob, startTraining } from "./modelLabApi";
import { useLoad, type Load } from "./useLoad";

/** How often the running job is read again. */
const POLL_MS = 3000;

/** The value of the base model choice that means "type the id instead". */
const OTHER_BASE = "__other__";

/**
 * The Training section: the form that starts a job, then the jobs with their progress, models and actions. While a job
 * runs, that one job is read again by id on a timer; the whole list is read again when the job ends, when a job starts,
 * and when the person asks. A reload keeps the list on screen until the new answer comes.
 */
export function TrainingPanel({ onCompare, busyReason = null }: { onCompare: (preset: ComparePreset) => void; busyReason?: string | null }) {
  const bases = useLoad<ModelLabTrainingBases, null>(null, () => listTrainingBases());
  const datasets = useLoad<ModelLabDataset[], null>(null, () => listDatasets());
  const jobs = useLoad<ModelLabTrainingJob[], null>(null, () => listTrainingJobs(), { keepData: true });
  // The newest read of the running job, merged over the list by id.
  const [live, setLive] = useState<ModelLabTrainingJob | null>(null);

  const shown: Load<ModelLabTrainingJob[]> =
    jobs.load.status === "ready" && live !== null
      ? { status: "ready", data: jobs.load.data.map((job) => (job.id === live.id ? live : job)) }
      : jobs.load;
  const runningId = shown.status === "ready" ? (shown.data.find(isJobRunning)?.id ?? null) : null;

  useChainedPolling(
    async () => {
      if (runningId === null) return;
      const result = await readTrainingJob(runningId);
      // An older backend has no single-job route: fall back to reading the list while the job runs.
      if (!result.ok) {
        jobs.retry();
        return POLL_MS;
      }
      setLive((held) => shareEqual(held, result.data));
      if (isJobRunning(result.data)) return POLL_MS;
      jobs.retry();
    },
    [runningId],
    { pauseWhenHidden: true },
  );

  const baseData = bases.load.status === "ready" ? bases.load.data : null;
  const datasetList = datasets.load.status === "ready" ? datasets.load.data : null;

  return (
    <div className="ml-panel">
      <TrainingEngine
        runtime={baseData ? (baseData.environment.runtime ?? null) : undefined}
        busyReason={busyReason}
        onChanged={bases.retry}
      />

      <section className="ml-make" aria-labelledby="ml-train-title">
        <h2 id="ml-train-title" className="ml-h2">
          Train a model
        </h2>
        <p className="ml-note">
          Training makes a new model from a base model and a dataset. Once it is done, the model is on this computer and can be
          compared with the base.
        </p>
        <p className="ml-notice ml-notice-warn" role="note">
          Training takes the whole GPU of this computer until it finishes or is stopped. Other models here will be slow while it runs.
        </p>

        {bases.load.status === "loading" && <p className="ml-note">Checking the training setup...</p>}
        {bases.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the training setup. {bases.load.message}</p>
            <Button size="sm" onClick={bases.retry}>
              Try again
            </Button>
          </div>
        )}
        {baseData && !baseData.environment.ready && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>
              Training is not set up on this computer yet.
              {baseData.environment.problem ? ` ${baseData.environment.problem}` : ""} Run scripts/model-lab/setup.sh in WSL, then try again.
            </p>
            <Button size="sm" onClick={bases.retry}>
              Check again
            </Button>
          </div>
        )}

        {datasets.load.status === "loading" && <p className="ml-note">Loading datasets...</p>}
        {datasets.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the datasets. {datasets.load.message}</p>
            <Button size="sm" onClick={datasets.retry}>
              Try again
            </Button>
          </div>
        )}

        {baseData && datasetList && (
          <NewTrainingForm
            key={`${baseData.bases.map((base) => base.id).join(",")}|${datasetList.map((dataset) => dataset.id).join(",")}`}
            bases={baseData.bases}
            datasets={datasetList}
            ready={baseData.environment.ready}
            busyReason={busyReason}
            onStarted={jobs.retry}
          />
        )}
      </section>

      <section className="ml-list" aria-labelledby="ml-jobs-title">
        <h2 id="ml-jobs-title" className="ml-h2">
          Training runs
        </h2>
        <TrainingJobs load={shown} onRetry={jobs.retry} onChanged={jobs.retry} onCompare={onCompare} />
      </section>
    </div>
  );
}

/** The form that starts a job. Its fields are checked as the user types; Start stays off until the form can be sent. */
function NewTrainingForm({
  bases,
  datasets,
  ready,
  busyReason,
  onStarted,
}: {
  bases: ModelLabTrainingBases["bases"];
  datasets: ModelLabDataset[];
  ready: boolean;
  busyReason: string | null;
  onStarted: () => void;
}) {
  const [form, setForm] = useState<TrainingForm>(() => defaultForm(bases, datasets));
  const [touched, setTouched] = useState<Partial<Record<TrainingField, true>>>({});
  const [starting, setStarting] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);
  const [started, setStarted] = useState<string | null>(null);

  const problems = trainingProblems(form, bases, datasets);
  const request = buildTrainingRequest(form, bases, datasets);
  const canStart = ready && busyReason === null && request !== null && !starting;
  const picked = bases.find((base) => base.id === form.baseId);
  // The advanced settings open by themselves when one of them holds a value that cannot be sent.
  const advancedProblem = ["epochs", "maxSteps", "learningRate", "maxSeqLength"].some((field) => problems[field as TrainingField] !== undefined);

  /** Hint for why Start is off, in the order the user can act on it. */
  const hint =
    busyReason ??
    (!ready
      ? "Training is not set up yet."
      : datasets.length === 0
        ? "Make a dataset first."
        : problems.name && touched.name === undefined
          ? "Enter a name to start."
          : request === null
            ? "Fix the marked fields first."
            : null);

  const change = (patch: Partial<TrainingForm>, field?: TrainingField) => {
    setForm((current) => ({ ...current, ...patch }));
    if (field) setTouched((current) => ({ ...current, [field]: true }));
    setStartError(null);
    setStarted(null);
  };

  const shownProblem = (field: TrainingField): string | undefined => (touched[field] ? problems[field] : undefined);

  const start = async () => {
    if (!request) return;
    setStarting(true);
    setStartError(null);
    setStarted(null);
    const result = await startTraining(request);
    setStarting(false);
    if (!result.ok) {
      setStartError(result.message);
      return;
    }
    setStarted(result.data.name);
    setForm((current) => ({ ...current, name: "" }));
    setTouched({});
    onStarted();
  };

  return (
    <form
      className="ml-train-form"
      onSubmit={(event) => {
        event.preventDefault();
        void start();
      }}
      noValidate
    >
      <div className="ml-choosers">
        <div className="ml-field">
          <label className="ml-label" htmlFor="ml-train-base">
            Base model
          </label>
          <select
            id="ml-train-base"
            className="ui-input"
            value={form.useCustomBase ? OTHER_BASE : form.baseId}
            aria-invalid={shownProblem("base") ? true : undefined}
            onChange={(event) =>
              event.target.value === OTHER_BASE
                ? change({ useCustomBase: true }, "base")
                : change({ useCustomBase: false, baseId: event.target.value }, "base")
            }
          >
            {bases.map((base) => (
              <option key={base.id} value={base.id}>
                {base.id} ({base.stockModel})
              </option>
            ))}
            <option value={OTHER_BASE}>Other model id...</option>
          </select>
          {!form.useCustomBase && picked && <p className="ml-setting-message">{picked.note}</p>}
          {shownProblem("base") && <p className="ml-setting-message ml-setting-error">{shownProblem("base")}</p>}
        </div>
        <div className="ml-field">
          <label className="ml-label" htmlFor="ml-train-dataset">
            Dataset
          </label>
          {datasets.length === 0 ? (
            <p className="ml-note">No datasets yet. Make one first.</p>
          ) : (
            <select
              id="ml-train-dataset"
              className="ui-input"
              value={form.datasetId}
              aria-invalid={shownProblem("dataset") ? true : undefined}
              onChange={(event) => change({ datasetId: event.target.value }, "dataset")}
            >
              {datasets.map((dataset) => (
                <option key={dataset.id} value={dataset.id}>
                  {dataset.name}, {dataset.examples.toLocaleString("en-US")} examples
                </option>
              ))}
            </select>
          )}
          {shownProblem("dataset") && <p className="ml-setting-message ml-setting-error">{shownProblem("dataset")}</p>}
        </div>
      </div>

      {form.useCustomBase && (
        <div className="ml-choosers">
          <div className="ml-field">
            <label className="ml-label" htmlFor="ml-train-custom-base">
              Base model id
            </label>
            <input
              id="ml-train-custom-base"
              className="ui-input"
              value={form.customBase}
              aria-invalid={shownProblem("base") ? true : undefined}
              onChange={(event) => change({ customBase: event.target.value }, "base")}
            />
          </div>
          <div className="ml-field">
            <label className="ml-label" htmlFor="ml-train-custom-stock">
              Stock model
            </label>
            <input
              id="ml-train-custom-stock"
              className="ui-input"
              value={form.customStock}
              placeholder="The model the base comes from"
              aria-invalid={shownProblem("customStock") ? true : undefined}
              onChange={(event) => change({ customStock: event.target.value }, "customStock")}
            />
            {shownProblem("customStock") && <p className="ml-setting-message ml-setting-error">{shownProblem("customStock")}</p>}
          </div>
        </div>
      )}

      <div className="ml-name">
        <label className="ml-label" htmlFor="ml-train-name">
          Name
        </label>
        <input
          id="ml-train-name"
          className="ui-input"
          value={form.name}
          placeholder="my-first-tune"
          maxLength={JOB_NAME_LIMIT}
          aria-invalid={shownProblem("name") ? true : undefined}
          aria-describedby="ml-train-name-help"
          onChange={(event) => change({ name: event.target.value }, "name")}
        />
        <p id="ml-train-name-help" className={shownProblem("name") ? "ml-setting-message ml-setting-error" : "ml-setting-message"}>
          {shownProblem("name") ?? `Up to ${JOB_NAME_LIMIT} characters. The trained model is named after it.`}
        </p>
      </div>

      <details className="ml-advanced" open={advancedProblem || undefined}>
        <summary>Advanced settings</summary>
        <div className="ml-advanced-grid">
          <NumberField
            id="ml-train-epochs"
            label="Epochs"
            help={`How many times training goes over the dataset. ${LIMITS.epochs.min} to ${LIMITS.epochs.max}.`}
            value={form.epochs}
            problem={shownProblem("epochs")}
            onChange={(value) => change({ epochs: value }, "epochs")}
          />
          <NumberField
            id="ml-train-max-steps"
            label="Maximum steps"
            help="Stop after this many steps. 0 lets the epochs decide the length."
            value={form.maxSteps}
            problem={shownProblem("maxSteps")}
            onChange={(value) => change({ maxSteps: value }, "maxSteps")}
          />
          <NumberField
            id="ml-train-learning-rate"
            label="Learning rate"
            help="How far each step moves the model. The default suits most runs."
            value={form.learningRate}
            problem={shownProblem("learningRate")}
            onChange={(value) => change({ learningRate: value }, "learningRate")}
          />
          <NumberField
            id="ml-train-seq"
            label="Longest example, in tokens"
            help={`Longer examples are cut to this length. ${LIMITS.maxSeqLength.min} to ${LIMITS.maxSeqLength.max}.`}
            value={form.maxSeqLength}
            problem={shownProblem("maxSeqLength")}
            onChange={(value) => change({ maxSeqLength: value }, "maxSeqLength")}
          />
        </div>
      </details>

      <div className="ml-field">
        <label className="ml-check">
          <input
            type="checkbox"
            checked={form.includeBaseline}
            onChange={(event) => change({ includeBaseline: event.target.checked })}
          />
          <span>Also export the untrained base</span>
        </label>
        <p className="ml-setting-message">Keeps the model from before training, so the trained one can be compared with it.</p>
      </div>

      <div className="ml-actions">
        <Button type="submit" variant="primary" disabled={!canStart}>
          {starting ? "Starting..." : "Start training"}
        </Button>
        {!canStart && !starting && hint && <span className="ml-note">{hint}</span>}
      </div>
      {startError && (
        <p className="ml-notice ml-notice-error" role="alert">
          {startError}
        </p>
      )}
      {started && (
        <p className="ml-notice ml-notice-ok" role="status">
          Started {started}. Its progress is below.
        </p>
      )}
    </form>
  );
}

/** One advanced setting: a text box that takes a number, with its plain help line and its problem when it has one. */
function NumberField({
  id,
  label,
  help,
  value,
  problem,
  onChange,
}: {
  id: string;
  label: string;
  help: string;
  value: string;
  problem: string | undefined;
  onChange: (value: string) => void;
}) {
  const helpId = `${id}-help`;
  return (
    <div className="ml-field">
      <label className="ml-label" htmlFor={id}>
        {label}
      </label>
      <input
        id={id}
        className="ui-input"
        inputMode="decimal"
        value={value}
        aria-invalid={problem ? true : undefined}
        aria-describedby={helpId}
        onChange={(event) => onChange(event.target.value)}
      />
      <p id={helpId} className={problem ? "ml-setting-message ml-setting-error" : "ml-setting-message"}>
        {problem ?? help}
      </p>
    </div>
  );
}
