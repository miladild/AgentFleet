"use client";

import { useEffect, useMemo, useState } from "react";
import type { ModelLabComparison, ModelLabMachine, ModelLabSourceSettings, ModelLabVariant } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";
import { Pill } from "../ui/Badge";
import {
  EVIDENCE_NOTE,
  LOAD_NOTE,
  REPEAT_CHOICES,
  type ComparePreset,
  baseOfVariant,
  sameModel,
  comparisonRows,
  failureText,
  isRunning,
  passText,
  progressText,
  sideTotals,
  startProblem,
  warmupText,
  type ComparisonRow,
} from "./compareModel";
import { elapsedText } from "./modelLabModel";
import {
  listComparisons,
  listMachines,
  listModels,
  listTasks,
  listVariants,
  readComparison,
  readSource,
  saveSource,
  startComparison,
  stopComparison,
  type LabResult,
} from "./modelLabApi";
import { useLoad, type Load } from "./useLoad";

/** How often a running comparison is read again. */
const POLL_MS = 2000;

/**
 * The Compare section: the source folder setting, then the comparison form, its progress and the side-by-side table. The
 * form is remounted when the folder changes, so its lists are read again from the new checkout. A preset picks the
 * baseline and candidate to start with; the user can still change both.
 */
export function ComparePanel({ preset = null, busyReason = null }: { preset?: ComparePreset | null; busyReason?: string | null }) {
  const source = useLoad<ModelLabSourceSettings, null>(null, () => readSource());
  const [editing, setEditing] = useState(false);
  const [saved, setSaved] = useState<string | null>(null);

  if (source.load.status === "loading") return <p className="ml-note">Loading the source folder...</p>;
  if (source.load.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the source folder setting. {source.load.message}</p>
        <Button size="sm" onClick={source.retry}>
          Try again
        </Button>
      </div>
    );
  }

  const sourceDir = saved ?? source.load.data.sourceDir;
  if (sourceDir === null || editing) {
    return (
      <SourceFolder
        current={sourceDir}
        onSaved={(folder) => {
          setSaved(folder);
          setEditing(false);
        }}
        onCancel={sourceDir === null ? null : () => setEditing(false)}
      />
    );
  }

  return (
    <div className="ml-compare">
      <p className="ml-note ml-source-line">
        Source folder: <span className="ml-source-path">{sourceDir}</span>{" "}
        <Button size="sm" variant="ghost" onClick={() => setEditing(true)}>
          Change folder
        </Button>
      </p>
      <CompareWork key={sourceDir} preset={preset} busyReason={busyReason} />
    </div>
  );
}

/** Asks for the Fleet source checkout, with the reason it is needed. Saving checks the folder on the backend. */
function SourceFolder({
  current,
  onSaved,
  onCancel,
}: {
  current: string | null;
  onSaved: (folder: string) => void;
  onCancel: (() => void) | null;
}) {
  const [value, setValue] = useState(current ?? "");
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  const save = async () => {
    setSaving(true);
    setMessage(null);
    const result = await saveSource(value.trim());
    setSaving(false);
    if (!result.ok) {
      setMessage(result.message);
      return;
    }
    onSaved(result.data.sourceDir ?? value.trim());
  };

  return (
    <section className="ml-make ml-source" aria-labelledby="ml-source-title">
      <h2 id="ml-source-title" className="ml-h2">
        Set the Fleet source folder
      </h2>
      <p className="ml-note">
        Comparisons run the candidate script and the benchmark tasks from the Fleet source checkout. The folder must hold
        scripts/Test-CandidateModel.ps1 and bench/tasks. It is saved on this PC only.
      </p>
      <div className="ml-field">
        <label className="ml-label" htmlFor="ml-source-dir">
          Source folder
        </label>
        <input
          id="ml-source-dir"
          className="ui-input"
          value={value}
          placeholder="The folder of the Fleet checkout"
          onChange={(event) => setValue(event.target.value)}
        />
      </div>
      <div className="ml-actions">
        <Button variant="primary" disabled={saving || value.trim() === ""} onClick={save}>
          {saving ? "Checking..." : "Save folder"}
        </Button>
        {onCancel && (
          <Button onClick={onCancel}>
            Cancel
          </Button>
        )}
      </div>
      {message && (
        <p className="ml-notice ml-notice-error" role="alert">
          {message}
        </p>
      )}
    </section>
  );
}

/** The form, the progress and the results. Reads its lists once per source folder. */
function CompareWork({ preset, busyReason }: { preset: ComparePreset | null; busyReason: string | null }) {
  const machines = useLoad<ModelLabMachine[], null>(null, () => listMachines());
  const variants = useLoad<ModelLabVariant[], null>(null, () => listVariants());
  const tasks = useLoad<string[], null>(null, () => listTasks());
  const recent = useLoad<ModelLabComparison[], null>(null, () => listComparisons(), { keepData: true });

  const [pickedNode, setPickedNode] = useState("");
  const machineList = machines.load.status === "ready" ? machines.load.data : [];
  const node = machineList.some((machine) => machine.node === pickedNode) ? pickedNode : machineList[0]?.node ?? "";

  // The models of a finished run are on one machine only, which may not be the first in the list or not be there at all.
  const presetNode = preset && variants.load.status === "ready" ? variants.load.data.find((variant) => sameModel(variant.name, preset.candidate))?.node ?? null : null;
  const presetOutOfReach = presetNode !== null && machines.load.status === "ready" && !machineList.some((machine) => machine.node === presetNode);
  useEffect(() => {
    if (presetNode !== null) setPickedNode(presetNode);
  }, [presetNode]);

  const models = useLoad<string[], string>(node, (key) => (key ? listModels(key) : emptyList()));
  const modelList = models.load.status === "ready" ? models.load.data : [];
  const [pickedBaseline, setPickedBaseline] = useState(preset?.baseline ?? "");
  const [pickedCandidate, setPickedCandidate] = useState(preset?.candidate ?? "");
  const baseline = modelList.find((model) => sameModel(model, pickedBaseline)) ?? modelList[0] ?? "";
  const candidate = modelList.find((model) => sameModel(model, pickedCandidate)) ?? modelList[1] ?? modelList[0] ?? "";

  const taskList = tasks.load.status === "ready" ? tasks.load.data : [];
  const [pickedTasks, setPickedTasks] = useState<string[] | null>(null);
  const selected = pickedTasks ?? taskList;
  const [repeat, setRepeat] = useState<number>(1);

  const [shown, setShown] = useState<ModelLabComparison | null>(null);
  const [starting, setStarting] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);
  const [stopping, setStopping] = useState(false);
  const [stopError, setStopError] = useState<string | null>(null);

  const recentList = recent.load.status === "ready" ? recent.load.data : [];
  const current = shown ?? recentList[0] ?? null;
  const running = isRunning(current);
  const runningId = running && current ? current.id : null;

  // A preset from another tab (a finished training run) picks the two models even when this tab is already open.
  useEffect(() => {
    if (!preset) return;
    setPickedBaseline(preset.baseline);
    setPickedCandidate(preset.candidate);
  }, [preset]);

  // While a comparison runs, its progress is read again on a timer and the list is read again when it ends.
  useChainedPolling(
    async (isCurrent) => {
      if (runningId === null) return;
      const result = await readComparison(runningId);
      if (!isCurrent()) return;
      if (!result.ok) return POLL_MS;
      setShown((held) => shareEqual(held, result.data));
      if (result.data.status === "running") return POLL_MS;
      recent.retry();
    },
    [runningId],
    { pauseWhenHidden: true },
  );

  const problem = startProblem({
    sourceSet: true,
    busyReason,
    running,
    node,
    baseline,
    candidate,
    tasks: selected,
    repeat,
  });

  const chooseCandidate = (value: string) => {
    setPickedCandidate(value);
    const base = baseOfVariant(variants.load.status === "ready" ? variants.load.data : [], node, value);
    if (base && modelList.includes(base)) setPickedBaseline(base);
  };

  const toggleTask = (task: string) => {
    setPickedTasks(selected.includes(task) ? selected.filter((entry) => entry !== task) : [...selected, task].sort());
  };

  const start = async () => {
    setStarting(true);
    setStartError(null);
    const result = await startComparison({ node, baseline, candidate, tasks: taskList.filter((task) => selected.includes(task)), repeat });
    setStarting(false);
    if (!result.ok) {
      setStartError(result.message);
      return;
    }
    setShown(result.data);
    recent.retry();
  };

  const stop = async () => {
    if (!current) return;
    setStopping(true);
    setStopError(null);
    const result = await stopComparison(current.id);
    setStopping(false);
    if (!result.ok) {
      setStopError(result.message);
      return;
    }
    setShown(result.data);
  };

  return (
    <div className="ml-compare-body">
      <section className="ml-make" aria-labelledby="ml-compare-title">
        <h2 id="ml-compare-title" className="ml-h2">
          Compare two models
        </h2>
        <p className="ml-note">{EVIDENCE_NOTE}</p>
        <p className="ml-note">{LOAD_NOTE}</p>

        {machines.load.status === "loading" && <p className="ml-note">Loading machines...</p>}
        {machines.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the machines. {machines.load.message}</p>
            <Button size="sm" onClick={machines.retry}>
              Try again
            </Button>
          </div>
        )}
        {presetOutOfReach && (
          <p className="ml-notice ml-notice-warn" role="note">
            The models of your run are in Ollama on {presetNode}, and another engine serves that machine now, so the benchmark cannot use them. To
            compare them here, choose Ollama as the engine of {presetNode} first: chat page, Config, Machines. Asking both models a question works
            without that.
          </p>
        )}
        {machines.load.status === "ready" && machineList.length === 0 && !presetOutOfReach && (
          <p className="ml-note">No text machine is set up yet. Add one in Machine settings first.</p>
        )}

        {machineList.length > 0 && (
          <div className="ml-choosers">
            <div className="ml-field">
              <label className="ml-label" htmlFor="ml-compare-machine">
                Machine
              </label>
              <select id="ml-compare-machine" className="ui-input" value={node} onChange={(event) => {
                setPickedNode(event.target.value);
                setPickedBaseline("");
                setPickedCandidate("");
              }}>
                {machineList.map((machine) => (
                  <option key={machine.node} value={machine.node}>
                    {machine.node}
                  </option>
                ))}
              </select>
            </div>
            <div className="ml-field">
              <label className="ml-label" htmlFor="ml-compare-baseline">
                Before (baseline)
              </label>
              <ModelSelect id="ml-compare-baseline" models={models.load} value={baseline} onChange={setPickedBaseline} onRetry={models.retry} />
            </div>
            <div className="ml-field">
              <label className="ml-label" htmlFor="ml-compare-candidate">
                After (candidate)
              </label>
              <ModelSelect id="ml-compare-candidate" models={models.load} value={candidate} onChange={chooseCandidate} onRetry={models.retry} />
              <p className="ml-setting-message">Picking a lab variant selects the model it was made from as the baseline.</p>
            </div>
          </div>
        )}

        {tasks.load.status === "loading" && <p className="ml-note">Loading tasks...</p>}
        {tasks.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the tasks. {tasks.load.message}</p>
            <Button size="sm" onClick={tasks.retry}>
              Try again
            </Button>
          </div>
        )}
        {tasks.load.status === "ready" && (
          <fieldset className="ml-tasks">
            <legend className="ml-label">Tasks</legend>
            <div className="ml-task-grid">
              {taskList.map((task) => (
                <label key={task} className="ml-task">
                  <input type="checkbox" checked={selected.includes(task)} onChange={() => toggleTask(task)} />
                  <span>{task}</span>
                </label>
              ))}
            </div>
          </fieldset>
        )}

        <div className="ml-field ml-repeat">
          <label className="ml-label" htmlFor="ml-compare-repeat">
            Runs per task
          </label>
          <select id="ml-compare-repeat" className="ui-input" value={repeat} onChange={(event) => setRepeat(Number(event.target.value))}>
            {REPEAT_CHOICES.map((choice) => (
              <option key={choice} value={choice}>
                {choice === 1 ? "1 run (weak evidence)" : `${choice} runs${choice === 3 ? " (better evidence)" : ""}`}
              </option>
            ))}
          </select>
        </div>

        <div className="ml-actions">
          <Button variant="primary" disabled={problem !== null || starting} onClick={start}>
            {starting ? "Starting..." : "Start comparison"}
          </Button>
          {problem !== null && !starting && <span className="ml-note">{problem}</span>}
        </div>
        {startError && (
          <p className="ml-notice ml-notice-error" role="alert">
            {startError}
          </p>
        )}
      </section>

      <section className="ml-list" aria-labelledby="ml-results-title">
        <h2 id="ml-results-title" className="ml-h2">
          Results
        </h2>
        {recent.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the comparisons. {recent.load.message}</p>
            <Button size="sm" onClick={recent.retry}>
              Try again
            </Button>
          </div>
        )}
        {current === null && recent.load.status === "ready" && <p className="ml-note">No comparison yet. Start one on the left.</p>}
        {current !== null && (
          <ComparisonView comparison={current} onStop={stop} stopping={stopping} stopError={stopError} />
        )}
        {recentList.length > 1 && (
          <details className="ml-recent">
            <summary>Earlier comparisons ({recentList.length - 1})</summary>
            <ul>
              {recentList.slice(1, 10).map((entry) => (
                <li key={entry.id}>
                  <button type="button" className="ml-recent-pick" onClick={() => setShown(entry)}>
                    {entry.baseline} against {entry.candidate} on {entry.node}, {statusWord(entry)}
                  </button>
                </li>
              ))}
            </ul>
          </details>
        )}
      </section>
    </div>
  );
}

/** One comparison: its state, progress or outcome, and the side-by-side table. */
function ComparisonView({
  comparison,
  onStop,
  stopping,
  stopError,
}: {
  comparison: ModelLabComparison;
  onStop: () => void;
  stopping: boolean;
  stopError: string | null;
}) {
  const rows = useMemo(() => comparisonRows(comparison), [comparison]);
  const baselineTotals = sideTotals(comparison.baselineResult);
  const candidateTotals = sideTotals(comparison.candidateResult);
  const progress = progressText(comparison);
  const hasTable = comparison.baselineResult !== null || comparison.candidateResult !== null;

  return (
    <div className="ml-compare-result" aria-live="polite">
      <div className="ml-base-head">
        <span className="ml-base-title">
          {comparison.baseline} against {comparison.candidate}
        </span>
        <Pill tone={statusTone(comparison)}>{statusWord(comparison)}</Pill>
      </div>
      <p className="ml-note">
        On {comparison.node}: {comparison.tasks.length} task{comparison.tasks.length === 1 ? "" : "s"}, {comparison.repeat} run
        {comparison.repeat === 1 ? "" : "s"} each.
      </p>

      {progress && (
        <div className="ml-progress">
          <p role="status">{progress}</p>
          <progress max={comparison.runsPerSide} value={comparison.completedRuns} aria-label="Runs done on this side" />
          <Button size="sm" onClick={onStop} disabled={stopping}>
            {stopping ? "Stopping..." : "Stop"}
          </Button>
        </div>
      )}
      {isRunning(comparison) && <RunningDetails comparison={comparison} />}
      {stopError && (
        <p className="ml-notice ml-notice-error" role="alert">
          {stopError}
        </p>
      )}

      {comparison.status === "failed" && (
        <div className="ml-notice ml-notice-error" role="alert">
          <p>{comparison.error ?? "The comparison failed."}</p>
          {comparison.outputTail.length > 0 && (
            <pre className="ml-output" aria-label="The last lines the script wrote">
              {comparison.outputTail.join("\n")}
            </pre>
          )}
        </div>
      )}
      {(comparison.status === "cancelled" || comparison.status === "interrupted") && (
        <p className="ml-note">
          {comparison.status === "cancelled"
            ? "Stopped on request. Results of the sides that finished are kept."
            : "The backend restarted before this comparison finished. Start it again to compare."}
        </p>
      )}

      {hasTable && (
        <div className="ml-compare-scroll" role="region" aria-label="Side-by-side results" tabIndex={0}>
          <table className="ml-compare-table">
            <caption className="ml-sr-only">Results per task for the baseline and the candidate</caption>
            <thead>
              <tr>
                <th scope="col" rowSpan={2}>
                  Task
                </th>
                <th scope="colgroup" colSpan={5}>
                  Baseline: {comparison.baseline}
                </th>
                <th scope="colgroup" colSpan={5}>
                  Candidate: {comparison.candidate}
                </th>
              </tr>
              <tr>
                {["Runs", "Passed hidden tests", "Plan status", "Attempts, minutes", "Failure class"].map((label) => (
                  <th key={`b-${label}`} scope="col">
                    {label}
                  </th>
                ))}
                {["Runs", "Passed hidden tests", "Plan status", "Attempts, minutes", "Failure class"].map((label) => (
                  <th key={`c-${label}`} scope="col">
                    {label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((row: ComparisonRow) => (
                <tr key={row.task}>
                  <th scope="row">{row.task}</th>
                  <td>{row.baseline.present ? row.baseline.runs : 0}</td>
                  <td>{passText(row.baseline)}</td>
                  <td>{row.baseline.present ? row.baseline.planStatus : "not run"}</td>
                  <td>
                    {row.baseline.present && row.baseline.runs > 0 ? `${row.baseline.attempts}, ${row.baseline.minutes}` : "-"}
                  </td>
                  <td>{failureText(row.baseline)}</td>
                  <td>{row.candidate.present ? row.candidate.runs : 0}</td>
                  <td>{passText(row.candidate)}</td>
                  <td>{row.candidate.present ? row.candidate.planStatus : "not run"}</td>
                  <td>
                    {row.candidate.present && row.candidate.runs > 0 ? `${row.candidate.attempts}, ${row.candidate.minutes}` : "-"}
                  </td>
                  <td>{failureText(row.candidate)}</td>
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr>
                <th scope="row">All tasks</th>
                <td>{baselineTotals?.runs ?? "-"}</td>
                <td>{baselineTotals ? `${baselineTotals.passed} of ${baselineTotals.runs}` : "-"}</td>
                <td>Totals</td>
                <td>{baselineTotals ? `${baselineTotals.minutes} min` : "-"}</td>
                <td>-</td>
                <td>{candidateTotals?.runs ?? "-"}</td>
                <td>{candidateTotals ? `${candidateTotals.passed} of ${candidateTotals.runs}` : "-"}</td>
                <td>Totals</td>
                <td>{candidateTotals ? `${candidateTotals.minutes} min` : "-"}</td>
                <td>-</td>
              </tr>
            </tfoot>
          </table>
        </div>
      )}
      {hasTable && (
        <p className="ml-note">
          These are counts for this comparison only. Three runs of each task give a better picture than one, and a single
          comparison does not rank the models.
        </p>
      )}
    </div>
  );
}

/** The details of a running comparison: its elapsed time, the task now, the warm-up of each side and the script's latest lines. Each is hidden while it is missing. */
function RunningDetails({ comparison }: { comparison: ModelLabComparison }) {
  const elapsed = elapsedText(comparison.elapsedSeconds);
  const warmup = warmupText({ baseline: comparison.baselineResult?.warmupSeconds, candidate: comparison.candidateResult?.warmupSeconds });
  const tail = comparison.outputTail ?? [];
  const now = [elapsed && `Elapsed ${elapsed}`, comparison.currentTask && `Current task: ${comparison.currentTask}`].filter(Boolean);
  return (
    <div className="ml-running-details">
      {now.length > 0 && <p className="ml-note">{now.join(". ")}</p>}
      {warmup && <p className="ml-note">{warmup}</p>}
      {tail.length > 0 && (
        <pre className="ml-output" aria-label="The latest lines the script wrote">
          {tail.join("\n")}
        </pre>
      )}
    </div>
  );
}

/** A model chooser with its own loading, empty and error states. */
function ModelSelect({
  id,
  models,
  value,
  onChange,
  onRetry,
}: {
  id: string;
  models: Load<string[]>;
  value: string;
  onChange: (value: string) => void;
  onRetry: () => void;
}) {
  if (models.status === "loading") return <p className="ml-note">Loading models...</p>;
  if (models.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the models. {models.message}</p>
        <Button size="sm" onClick={onRetry}>
          Try again
        </Button>
      </div>
    );
  }
  if (models.data.length === 0) return <p className="ml-note">This machine has no models installed.</p>;
  return (
    <select id={id} className="ui-input" value={value} onChange={(event) => onChange(event.target.value)}>
      {models.data.map((entry) => (
        <option key={entry} value={entry}>
          {entry}
        </option>
      ))}
    </select>
  );
}

function statusWord(comparison: ModelLabComparison): string {
  switch (comparison.status) {
    case "running":
      return "running";
    case "done":
      return "finished";
    case "failed":
      return "failed";
    case "cancelled":
      return "stopped";
    case "interrupted":
      return "interrupted";
  }
}

function statusTone(comparison: ModelLabComparison): "green" | "red" | "amber" | "plain" {
  if (comparison.status === "done") return "green";
  if (comparison.status === "failed") return "red";
  if (comparison.status === "running") return "amber";
  return "plain";
}

/** A read that has nothing to read: no machine chosen yet. */
function emptyList(): Promise<LabResult<string[]>> {
  return Promise.resolve({ ok: true, data: [] });
}
