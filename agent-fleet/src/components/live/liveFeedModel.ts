import type { Plan } from "@/wire/plan";
import type { PlanRunEvent } from "@/wire/runEvents";
import type { LivePlan } from "./liveTypes";
import { failureLine } from "./why";
import { kindWords } from "@/components/shared/textFormat";
import type { LiveEvent, LiveNode } from "@/wire/live";

/** A plan as the live view holds it (declared in liveTypes.ts so the log helpers can name it without a cycle). */
export type { LivePlan };

/** A line of the log: an event of the plan's record or of its run log, in one shape. */
export type LogLine = {
  key: string;
  at: number;
  step: number | null;
  node: string | null;
  kind: string;
  text: string;
  tone: "info" | "good" | "bad" | "warn" | "dim" | "accent";
};

/** What the live view knows about one step's activity: where it runs, its last action, and how many tool calls and repair rounds it has had. */
export type StepActivity = {
  node: string | null;
  workspaceNode: string | null;
  lastAction: string | null;
  lastAt: number | null;
  toolCalls: number;
  /** Where the step is on the repair ladder (see the run log's rung-changed lines), when it has been on it. */
  rung: number | null;
  round: number | null;
  /** How many times the run started the step over by itself (step-retried in the run log). */
  retries: number;
};

/** The rungs of the repair ladder, in a few words. */
export const RUNG_NAME: Record<number, string> = {
  1: "requested tier",
  2: "hub model, same conversation",
  3: "fresh conversation with a brief",
};

const CLASS_WORDS: Record<string, string> = {
  Passed: "passed",
  CodeProgress: "failed, but the failures changed",
  Regression: "failed, and broke tests that passed before",
  Stall: "same failures, no file changed",
  NoOp: "nothing changed",
  Infra: "a machine did not answer",
  Environment: "environment problem",
  CheckDefect: "the check itself is broken",
  Unknown: "unknown failure",
};

/** The most events the live feed keeps when it merges new ones; the oldest beyond this are dropped. */
export const MAX_EVENTS = 800;

const RUN_TONE: Record<string, LogLine["tone"]> = {
  "check-passed": "good",
  "step-done": "good",
  "plan-done": "good",
  "check-failed": "bad",
  "final-validation-failed": "bad",
  "model-failed": "bad",
  "workspace-failed": "bad",
  "attempt-timed-out": "bad",
  "plan-blocked": "bad",
  "parallel-fallback": "warn",
  "work-restored": "warn",
  "step-skipped": "warn",
  waiting: "warn",
  stopped: "warn",
  "parallel-started": "accent",
  "run-started": "accent",
  resumed: "accent",
  "machine-selected": "accent",
  "recovery-routed": "warn",
  "final-validation-started": "accent",
  "final-validation-passed": "good",
  "run-deadline-exceeded": "bad",
  "run-lease-busy": "warn",
  "retry-approved": "accent",
  "rung-changed": "accent",
  "round-rolled-back": "warn",
  "step-time-limit": "bad",
  "step-parked": "warn",
  "step-retried": "accent",
  "plan-needs-attention": "warn",
  "check-healed": "good",
  "check-audit": "warn",
  "step-review": "accent",
  "fixed-tests-review": "accent",
  "environment-repaired": "good",
  "blocker-reported": "warn",
};

// A line of the run log in words: which attempt, on which tier, and the part of the detail that matters.
function runText(event: PlanRunEvent): string {
  const firstLine = (event.detail ?? "").split("\n").find((line) => line.trim())?.trim() ?? "";
  const tail = (text: string) => (text ? ` · ${text.slice(0, 200)}` : "");
  const route = [
    (event.modelNode ?? event.node) ? `model ${(event.modelNode ?? event.node)}` : null,
    event.workspaceNode ? `workspace ${event.workspaceNode}` : null,
  ].filter(Boolean).join(" · ");
  const routeText = route ? ` · ${route}` : "";
  const ladder = event.rung != null ? ` · rung ${event.rung}${event.round != null ? `, round ${event.round}` : ""}` : "";
  switch (event.kind) {
    case "attempt-started":
      return `attempt ${event.attempt ?? "?"}${ladder} on ${event.tier ?? "?"}${routeText}${tail(firstLine)}`;
    case "attempt-ended":
      return `attempt ${event.attempt ?? "?"}${ladder} ended${tail(firstLine)}`;
    case "check-failed":
      return `✖ check failed on attempt ${event.attempt ?? "?"}${ladder}${tail(failureLine(event.detail ?? ""))}`;
    case "round-classified": {
      if (event.round == null && !event.failureClass) return `round classified${tail(firstLine)}`;
      const files = event.changedFiles?.length
        ? ` · changed ${event.changedFiles.slice(0, 3).join(", ")}${event.changedFiles.length > 3 ? ` +${event.changedFiles.length - 3}` : ""}`
        : event.filesChanged === 0 ? " · changed no file" : "";
      return `round ${event.round ?? "?"}${event.rung != null ? ` (rung ${event.rung})` : ""}: ${CLASS_WORDS[event.failureClass ?? ""] ?? event.failureClass ?? "classified"}${files}`;
    }
    case "rung-changed":
      return event.detail || `moved to rung ${event.rung ?? "?"}`;
    case "round-rolled-back":
      return event.detail || `round ${event.round ?? "?"} was undone`;
    case "step-time-limit":
      return event.detail || "the step used its working time";
    case "check-healed":
      return `the check was changed${event.checkBefore != null && event.checkAfter != null ? `: ${event.checkBefore} → ${event.checkAfter}` : ""}${tail(firstLine)}`;
    case "check-audit":
    case "step-review":
    case "fixed-tests-review":
    case "environment-repaired":
    case "blocker-reported":
      return firstLine || kindWords(event.kind);
    case "check-passed":
      return `✔ check passed${tail(firstLine)}`;
    default:
      return `${kindWords(event.kind)}${routeText}${tail(firstLine)}`;
  }
}

function recordTone(event: LiveEvent): LogLine["tone"] {
  if (event.kind === "verification" || event.kind === "tool-result") return event.ok === false ? "bad" : event.kind === "verification" ? "good" : "dim";
  if (event.kind === "assistant-output") return "accent";
  if (event.kind === "route") return "dim";
  return "info";
}

/** The latest machine, workspace, repair rung and round of each step, from the live events and the plan's run log. */
export function buildStepActivity(events: LiveEvent[], planEvents: Plan["events"]): Map<number, StepActivity> {
  const byStep = new Map<number, StepActivity>();
  for (const event of events) {
    if (event.step === null) continue;
    const entry = byStep.get(event.step) ?? { node: null, workspaceNode: null, lastAction: null, lastAt: null, toolCalls: 0, rung: null, round: null, retries: 0 };
    if (event.kind === "route" && event.node) entry.node = event.node;
    if (event.kind === "tool-call") {
      entry.toolCalls += 1;
      entry.lastAction = event.text;
    }
    entry.lastAt = Date.parse(event.at);
    byStep.set(event.step, entry);
  }
  for (const event of planEvents ?? []) {
    if (event.stepId === null) continue;
    const entry = byStep.get(event.stepId) ?? { node: null, workspaceNode: null, lastAction: null, lastAt: null, toolCalls: 0, rung: null, round: null, retries: 0 };
    if (event.modelNode ?? event.node) entry.node = event.modelNode ?? event.node;
    if (event.workspaceNode) entry.workspaceNode = event.workspaceNode;
    // The latest rung and round the log names; a climb starts the new rung's rounds again.
    if (event.rung != null) entry.rung = event.rung;
    if (event.kind === "step-retried") entry.retries += 1;
    if (event.kind === "rung-changed") entry.round = null;
    else if (event.round != null) entry.round = event.round;
    byStep.set(event.stepId, entry);
  }
  return byStep;
}

/** The log lines of a plan, the live events and the run log together, in time order. */
export function buildLog(events: LiveEvent[], planEvents: Plan["events"]): LogLine[] {
  // Tool calls and results carry no machine in the record: they belong to the machine that took the step's latest
  // model call before them.
  const current = new Map<number, string>();
  const lines: LogLine[] = events.map((event) => {
    if (event.step !== null && event.node && (event.kind === "route" || event.kind === "assistant-output")) current.set(event.step, event.node);
    return {
      key: `r${event.id}`,
      at: Date.parse(event.at),
      step: event.step,
      node: event.node ?? (event.step === null ? null : current.get(event.step) ?? null),
      kind: event.kind,
      text: event.text,
      tone: recordTone(event),
    };
  });
  // The run log has no ids and the backend trims its oldest entries, so a position would name a different entry after
  // a trim: each entry is keyed by what it is, with a count for entries that are alike in every part of the key.
  const alike = new Map<string, number>();
  (planEvents ?? []).forEach((event: PlanRunEvent) => {
    const base = `p${event.atUtc}|${event.kind}|${event.stepId ?? ""}|${event.attempt ?? ""}|${event.rung ?? ""}|${event.round ?? ""}`;
    const count = alike.get(base) ?? 0;
    alike.set(base, count + 1);
    lines.push({
      key: count === 0 ? base : `${base}#${count}`,
      at: Date.parse(event.atUtc),
      step: event.stepId,
      node: event.modelNode ?? event.node,
      kind: event.kind,
      text: runText(event),
      tone: event.kind === "round-classified"
        ? event.failureClass === "Passed" ? "good" : ["NoOp", "Stall", "Regression"].includes(event.failureClass ?? "") ? "warn" : "info"
        : RUN_TONE[event.kind] ?? "info",
    });
  });
  // Lines at the same moment: run log first, then the record, each in its own order (the sort is stable, so the order
  // they were added in holds).
  const sourceRank = (line: LogLine) => (line.key.startsWith("p") ? 0 : 1);
  return lines.sort((a, b) => a.at - b.at || sourceRank(a) - sourceRank(b));
}

/**
 * Appends the events of a poll to those already held, skipping any whose id is already held, and keeps only the
 * newest `max`. The order is the order received.
 */
export function mergeEvents(current: LiveEvent[], fresh: LiveEvent[], max: number): LiveEvent[] {
  const seen = new Set(current.map((event) => event.id));
  const merged = [...current, ...fresh.filter((event) => !seen.has(event.id))];
  return merged.length > max ? merged.slice(merged.length - max) : merged;
}

/** The id to ask for next: the newest of `after` and the ids of the fresh events. */
export function nextAfter(after: number, fresh: LiveEvent[]): number {
  return Math.max(after, ...fresh.map((event) => event.id));
}
