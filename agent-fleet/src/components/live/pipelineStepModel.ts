import type { PlanStep } from "@/wire/plan";
import type { Edge, Stage } from "./pipelineLayout";
import type { StepActivity } from "./liveFeedModel";
import type { Why } from "./why";
import { shareEqual } from "../shared/shareEqual.ts";

/**
 * Whether two sets of a step card's props draw the same card. A new read of the run rebuilds the placed steps, the
 * activity and the failures as new objects even for steps nothing happened to, so those are compared by value; the
 * functions, colour, selection and flash are compared as they are.
 */
export function sameStepCard<T extends object>(before: T, after: T): boolean {
  const keys = Object.keys(after) as (keyof T)[];
  return keys.length === Object.keys(before).length && keys.every((key) => shareEqual(before[key], after[key]) === before[key]);
}

/** Whether the user skipped the step by hand: it counts as done with nothing checked, and its note says so. */
export function isSkippedStep(step: PlanStep): boolean {
  return step.status === "done" && Boolean(step.note?.startsWith("Skipped by the user"));
}

/** A step the run started over by itself, in a few words: "retried" or "retried ×2". */
export function retryLabel(retries: number): string {
  return retries > 1 ? `retried ×${retries}` : "retried";
}

function passedText(step: PlanStep, activity: StepActivity | undefined): string {
  const passed = step.attempts > 1 ? `passed on attempt ${step.attempts}` : "passed its check";
  // A step the run started over looks like a first-time pass otherwise: its attempt count starts again too.
  const retries = activity?.retries ?? 0;
  return retries > 0 ? `${passed} after it was ${retryLabel(retries)}` : passed;
}

function pendingText(step: PlanStep, waiting: number[]): string {
  if (waiting.length > 0) return `waiting on ${waiting.map((id) => `#${id}`).join(" ")}`;
  return step.verify ? `check: ${step.verify}` : "waiting";
}

/** The line under a step's name: what it is doing, or how it ended. */
export function stepFooter(step: PlanStep, activity: StepActivity | undefined, waiting: number[], failure: Why | undefined): string {
  if (step.status === "running") return activity?.lastAction ?? "thinking…";
  if (isSkippedStep(step)) return "skipped by you, not checked";
  if (step.status === "done") return passedText(step, activity);
  if (step.status === "failed" || step.status === "parked") {
    return failure?.short ?? step.note ?? (step.status === "parked" ? "parked" : "check failed");
  }
  return pendingText(step, waiting);
}

/** Whether a step's model chips are shown: only once it has run, failed or been parked, and not when skipped. */
export function showsRouteChips(step: PlanStep): boolean {
  return (step.status === "running" || step.status === "done" || step.status === "failed" || step.status === "parked") && !isSkippedStep(step);
}

/** The steps each step runs alongside: a parallel group, not merely steps that do not depend on each other. */
export function parallelSiblings(stages: Stage[]): Map<number, number[]> {
  return new Map<number, number[]>(
    stages.flatMap((stage) =>
      stage.map(
        (step) =>
          [step.id, stage.filter((other) => other.id !== step.id && step.parallelGroup && other.parallelGroup === step.parallelGroup).map((other) => other.id)] as const,
      ),
    ),
  );
}

/** Whether a key press activates a step card, the way it would a real button: Enter or Space. */
export function isActivationKey(key: string): boolean {
  return key === "Enter" || key === " " || key === "Spacebar";
}

/**
 * A sentence for screen readers about steps whose status changed between two step lists, or "" when none did. Only
 * status changes are announced, never log lines, so the live region stays quiet while a step works.
 */
export function statusChangeText(before: ReadonlyMap<number, string>, steps: readonly Pick<PlanStep, "id" | "title" | "status">[]): string {
  if (before.size === 0) return "";
  const changes = steps
    .filter((step) => before.has(step.id) && before.get(step.id) !== step.status)
    .map((step) => `Step ${step.id}, ${step.title}: ${STATUS_SPOKEN[step.status] ?? step.status}.`);
  return changes.join(" ");
}

const STATUS_SPOKEN: Record<string, string> = {
  pending: "waiting",
  running: "running",
  done: "passed",
  failed: "failed",
  parked: "parked",
};

/** A live edge glows while it carries work ("hot"), is "done" once its target has passed, or is plain. */
export function edgeKind(edge: Edge): "hot" | "done" | "" {
  if (edge.to.step.status === "running" && edge.from.step.status === "done") return "hot";
  if (edge.to.step.status === "done" || (edge.from.step.status === "done" && edge.to.step.status !== "pending")) return "done";
  return "";
}
