import type { ModelLabComparison, ModelLabSide, ModelLabVariant } from "@/wire/modelLab";
import { elapsedText } from "./modelLabModel";

/*
  The comparison's rules that do not need the screen: the table rows per task, the totals, the progress line, the
  variant-to-base preselect and the checks before a start. The backend checks again; this keeps the form honest.
*/

/** What the page says about the strength of the evidence. */
export const EVIDENCE_NOTE =
  "One run of a task is weak evidence. Three runs of each task are better, and the tasks you pick matter as much as the count.";

/** What the page says about the load on the machine. */
export const LOAD_NOTE =
  "The benchmark keeps the chosen machine busy while it runs, so plan runs on it wait. A comparison cannot start while a plan runs or is approved.";

/** The repeat counts the form offers. */
/** Two models to start the comparison with, as another tab (such as Training) asks for them. */
export type ComparePreset = { baseline: string; candidate: string };

export const REPEAT_CHOICES = [1, 2, 3, 4, 5] as const;

/** One side's figures for one task. `present` is false when the comparison has no result for that side yet. */
export type SideCell = {
  present: boolean;
  runs: number;
  passed: number;
  planStatus: string;
  attempts: number;
  minutes: number;
  failureClass: string;
};

/** One row of the comparison table: a task with the baseline's and the candidate's figures. */
export type ComparisonRow = { task: string; baseline: SideCell; candidate: SideCell };

const NOT_RUN: SideCell = { present: false, runs: 0, passed: 0, planStatus: "not run", attempts: 0, minutes: 0, failureClass: "" };

function cellOf(side: ModelLabSide | null, task: string): SideCell {
  const found = side?.tasks.find((entry) => entry.task === task);
  if (!found) return { ...NOT_RUN };
  return {
    present: true,
    runs: found.runs,
    passed: found.passedHidden,
    planStatus: found.planStatus,
    attempts: found.attempts,
    minutes: found.minutes,
    failureClass: found.failureClass,
  };
}

/** One row per task the comparison asked for, in the order it asked. */
export function comparisonRows(comparison: Pick<ModelLabComparison, "tasks" | "baselineResult" | "candidateResult">): ComparisonRow[] {
  return comparison.tasks.map((task) => ({
    task,
    baseline: cellOf(comparison.baselineResult, task),
    candidate: cellOf(comparison.candidateResult, task),
  }));
}

/** The totals line for a side: runs, runs that passed the hidden tests, and minutes. Null while the side has no result. */
export function sideTotals(side: ModelLabSide | null): { runs: number; passed: number; minutes: number } | null {
  if (!side) return null;
  return { runs: side.totals.runs, passed: side.totals.passedHidden, minutes: side.totals.minutes };
}

/** "2 of 3" for a passed count over a run count, or "no runs" when the side did not run the task. */
export function passText(cell: SideCell): string {
  if (!cell.present || cell.runs === 0) return "no runs";
  return `${cell.passed} of ${cell.runs}`;
}

/** The failure class on screen: a dash when nothing failed or there was no run. */
export function failureText(cell: SideCell): string {
  if (!cell.present || cell.runs === 0) return "-";
  return cell.failureClass === "" ? "none" : cell.failureClass;
}

/** Whether the comparison is still working. */
export function isRunning(comparison: Pick<ModelLabComparison, "status"> | null): boolean {
  return comparison?.status === "running";
}

/** The progress line while a comparison runs, or null when it does not. */
export function progressText(comparison: ModelLabComparison): string | null {
  if (!isRunning(comparison)) return null;
  if (comparison.side === null) return "Starting the comparison...";
  const label = comparison.side === "baseline" ? "baseline" : "candidate";
  return `Running the ${label}: ${comparison.completedRuns} of ${comparison.runsPerSide} runs done.`;
}

/**
 * The warm-up time of each side as one line, such as "Warm-up: baseline 12 s, candidate 8 s". A side without a number is
 * left out; null when neither side has one.
 */
export function warmupText(warmup: { baseline?: number | null; candidate?: number | null } | null | undefined): string | null {
  if (!warmup) return null;
  const parts = [
    ["baseline", elapsedText(warmup.baseline)],
    ["candidate", elapsedText(warmup.candidate)],
  ].flatMap(([side, text]) => (text === null ? [] : [`${side} ${text}`]));
  return parts.length === 0 ? null : `Warm-up: ${parts.join(", ")}`;
}

/** The name a model has on the machine with the tag Ollama adds when there is none. */
function withTag(name: string): string {
  return name.includes(":") ? name : `${name}:latest`;
}

/** Whether two Ollama model names are the same model. */
export function sameModel(first: string, second: string): boolean {
  return withTag(first) === withTag(second);
}

/** The base model a lab variant was made from, when the chosen model is one of the lab's variants on that machine. */
export function baseOfVariant(variants: ModelLabVariant[], node: string, model: string): string | null {
  const variant = variants.find((entry) => entry.node === node && sameModel(entry.name, model));
  return variant ? variant.baseModel : null;
}

/** The first problem with a comparison request, in plain words, or null when it can start. */
export function startProblem(input: {
  sourceSet: boolean;
  /** The reason the lab is busy with another job, or null when it is free. */
  busyReason?: string | null;
  running: boolean;
  node: string;
  baseline: string;
  candidate: string;
  tasks: string[];
  repeat: number;
}): string | null {
  if (!input.sourceSet) return "Set the Fleet source folder first.";
  if (input.busyReason) return input.busyReason;
  if (input.running) return "A comparison is already running. Wait for it or stop it.";
  if (input.node === "") return "Pick a machine.";
  if (input.baseline === "" || input.candidate === "") return "Pick a baseline and a candidate.";
  if (sameModel(input.baseline, input.candidate)) return "Pick two different models.";
  if (input.tasks.length === 0) return "Choose at least one task.";
  if (!REPEAT_CHOICES.some((choice) => choice === input.repeat)) return "Repeat must be from 1 to 5.";
  return null;
}

/** Whether a finished comparison's result is worth a verdict line: both sides have totals. */
export function bothSidesDone(comparison: ModelLabComparison): boolean {
  return comparison.baselineResult !== null && comparison.candidateResult !== null;
}
