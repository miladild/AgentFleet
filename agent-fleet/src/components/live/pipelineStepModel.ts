import type { PlanStep } from "../plan/PlanCard";
import type { Edge, Stage } from "./pipelineLayout";
import type { StepActivity } from "./useLiveFeed";
import type { Why } from "./why";

/** Whether the user skipped the step by hand: it counts as done with nothing checked, and its note says so. */
export function isSkippedStep(step: PlanStep): boolean {
  return step.status === "done" && Boolean(step.note?.startsWith("Skipped by the user"));
}

function passedText(step: PlanStep): string {
  return step.attempts > 1 ? `passed on attempt ${step.attempts}` : "passed its check";
}

function pendingText(step: PlanStep, waiting: number[]): string {
  if (waiting.length > 0) return `waiting on ${waiting.map((id) => `#${id}`).join(" ")}`;
  return step.verify ? `check: ${step.verify}` : "waiting";
}

/** The line under a step's name: what it is doing, or how it ended. */
export function stepFooter(step: PlanStep, activity: StepActivity | undefined, waiting: number[], failure: Why | undefined): string {
  if (step.status === "running") return activity?.lastAction ?? "thinking…";
  if (isSkippedStep(step)) return "skipped by you, not checked";
  if (step.status === "done") return passedText(step);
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

/** A live edge glows while it carries work ("hot"), is "done" once its target has passed, or is plain. */
export function edgeKind(edge: Edge): "hot" | "done" | "" {
  if (edge.to.step.status === "running" && edge.from.step.status === "done") return "hot";
  if (edge.to.step.status === "done" || (edge.from.step.status === "done" && edge.to.step.status !== "pending")) return "done";
  return "";
}
