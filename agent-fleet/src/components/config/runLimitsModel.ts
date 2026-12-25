import type { FleetConfigData, PlanLimitInEffect, PlanLimitName, PlanLimitRange, PlanLimitSource } from "@/wire/config";

/** One plan-run limit as the Run limits tab shows it: its name, a plain-words label and what it does. */
export type RunLimitField = { name: PlanLimitName; label: string; help: string };

/** The time limits first (they may differ per machine for the attempt time), then the counts. */
export const RUN_LIMIT_FIELDS: RunLimitField[] = [
  { name: "attemptMinutes", label: "Time per round", help: "The longest one round of model work at a step may take. The timer restarts each round." },
  { name: "stepMinutes", label: "Working time per step", help: "The total working time one step may use over all its attempts." },
  { name: "runHours", label: "Run deadline", help: "The longest a whole plan run may take before it stops." },
  { name: "toolCallsPerRound", label: "Tool calls per round", help: "How many tool calls a model may make in one round." },
  { name: "roundsPerStage", label: "Rounds per repair stage", help: "How many rounds a step gets in each repair stage." },
  { name: "attemptsPerStep", label: "Attempts per step", help: "How many attempts a step gets before it is parked." },
  { name: "modelWaitMinutes", label: "Wait for a missing model", help: "How long a step waits for its own model before it borrows another machine's." },
];

const SOURCE_WORDS: Record<PlanLimitSource, string> = {
  machine: "this machine's setting",
  fleet: "the fleet setting",
  environment: "environment",
  default: "default",
};

/**
 * The value an edited number field holds: null when it is empty (back to the fallback), else the typed number. A value that is
 * not a number stays NaN so validation can name it.
 */
export function parseLimitInput(text: string): number | null {
  const trimmed = text.trim();
  if (trimmed === "") return null;
  return Number(trimmed);
}

/** The message for a limit value outside its range, in the style the backend uses; null when the value is fine or empty. */
export function limitError(value: number | null | undefined, range: Pick<PlanLimitRange, "min" | "max" | "unit">, label: string, emptyMeans: string): string | null {
  if (value === null || value === undefined) return null;
  if (Number.isInteger(value) && value >= range.min && value <= range.max) return null;
  return `${label} must be a whole number from ${range.min} to ${range.max} ${range.unit}, or leave it empty for ${emptyMeans}.`;
}

/** The placeholder of an empty limit field: the value that applies then, with where it comes from, e.g. "30 (default)". */
export function fallbackPlaceholder(fallback: PlanLimitInEffect | undefined): string {
  if (!fallback) return "";
  return `${fallback.value} (${fallback.source === "environment" ? "environment" : "default"})`;
}

/** The small line under a limit field: what is in effect now and where it comes from. */
export function inEffectText(effect: PlanLimitInEffect | undefined, unit: string): string {
  if (!effect) return "Not known yet.";
  return `In effect now: ${effect.value} ${unit} (${SOURCE_WORDS[effect.source]}).`;
}

/** The range hint of a limit field, e.g. "5 to 240 minutes". */
export function rangeHint(range: Pick<PlanLimitRange, "min" | "max" | "unit">): string {
  return `${range.min} to ${range.max} ${range.unit}`;
}

/** The placeholder of a machine's empty attempt-time field: the fleet-wide value, e.g. "30 (fleet-wide)". */
export function machineAttemptPlaceholder(fleetWide: PlanLimitInEffect | undefined): string {
  return fleetWide ? `${fleetWide.value} (fleet-wide)` : "Fleet-wide";
}

/** The label used in a machine's attempt-time message. */
export const MACHINE_ATTEMPT_LABEL = "Time per round";

/** The label of the field for the context size a machine's server was started with. */
export const CONTEXT_LENGTH_LABEL = "Context size";

/** The context sizes the backend accepts for a machine (see Config/FleetConfigStoreValidation.cs). */
export const CONTEXT_LENGTH_RANGE = { min: 2048, max: 1048576, unit: "tokens" };

/** The message for a context size the backend would refuse; null when it is fine or empty. */
export function contextLengthError(value: number | null | undefined, label = CONTEXT_LENGTH_LABEL): string | null {
  return limitError(value, CONTEXT_LENGTH_RANGE, label, "no set size");
}

/** Every limit, machine context size and machine attempt time in the draft that is out of range, as messages; empty when the draft can be saved. */
export function draftLimitErrors(draft: FleetConfigData): string[] {
  const errors: string[] = [];
  for (const node of draft.nodes) {
    const message = contextLengthError(node.contextLength, `${CONTEXT_LENGTH_LABEL} on ${node.name}`);
    if (message) errors.push(message);
  }
  const ranges = draft.limitRanges;
  if (!ranges) return errors;
  for (const field of RUN_LIMIT_FIELDS) {
    const message = limitError(draft.limits?.[field.name], ranges[field.name], field.label, "the environment or default value");
    if (message) errors.push(message);
  }
  for (const node of draft.nodes) {
    const message = limitError(node.attemptMinutes, ranges.attemptMinutes, `${MACHINE_ATTEMPT_LABEL} on ${node.name}`, "the fleet-wide value");
    if (message) errors.push(message);
  }
  return errors;
}

/** The draft with one fleet-wide limit set (a number) or cleared (null). */
export function withLimit(draft: FleetConfigData, name: PlanLimitName, value: number | null): FleetConfigData {
  const limits = { ...(draft.limits ?? emptyLimits()), [name]: value };
  return { ...draft, limits };
}

function emptyLimits(): Record<PlanLimitName, number | null> {
  return Object.fromEntries(RUN_LIMIT_FIELDS.map((field) => [field.name, null])) as Record<PlanLimitName, number | null>;
}
