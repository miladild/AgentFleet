import type { ModelLabBase, ModelLabSettingView, ModelLabStatus, ModelLabVariantRequest } from "@/wire/modelLab";

/*
  The model lab's rules that do not need the screen: which settings the user changed, what each one is worth in
  words, and the body of a create request. The server checks the ranges and names again; this only keeps the form
  honest while the user types.
*/

/** What the page shows for a value that is not set. */
export const NOT_SET = "Not set";

/** The badge for a setting that a plan run picks up. */
export const PLAN_LABEL = "Changes plan runs";

/** The badge for a setting that a plan run does not pick up. */
export const NO_EFFECT_LABEL = "No effect on plan runs";

/** The prefix the server adds to a variant name that lacks it. */
const VARIANT_PREFIX = "lab-";

/** The same shape the server accepts for a variant name, prefix included. */
const VARIANT_NAME = /^lab-[a-z0-9][a-z0-9._-]{0,59}(:[a-z0-9._-]{1,30})?$/;

/** The state of one setting row: nothing typed, a value that differs from the base, a value the same as the base, or a problem. */
export type RowState =
  | { kind: "empty" }
  | { kind: "same" }
  | { kind: "changed"; value: unknown }
  | { kind: "invalid"; problem: string };

/** One setting as the editor shows it. */
export type SettingRow = {
  setting: ModelLabSettingView;
  /** The base value as text, or NOT_SET. */
  base: string;
  /** What the user typed. Empty keeps the base value. */
  input: string;
  state: RowState;
  /** The badge text for the setting, which depends only on the setting. */
  badge: string;
  /** True when the setting reaches plan runs; the editor uses it to pick the badge's tone. */
  reachesPlanRuns: boolean;
};

/** The value the base model holds for a setting: the system prompt for "system", otherwise the parameter of that name. */
export function baseValueOf(base: ModelLabBase, setting: ModelLabSettingView): unknown {
  return setting.kind === "text" ? base.system : base.parameters[setting.name];
}

/** The text for a base value on screen. */
export function formatValue(value: unknown): string {
  if (value === undefined || value === null || value === "") return NOT_SET;
  if (Array.isArray(value)) return value.length === 0 ? NOT_SET : value.map(String).join(", ");
  return String(value);
}

/** The label and tone of a setting's badge. */
export function planBadge(setting: ModelLabSettingView): { text: string; tone: "green" | "plain" } {
  return setting.affectsPlanRuns ? { text: PLAN_LABEL, tone: "green" } : { text: NO_EFFECT_LABEL, tone: "plain" };
}

/** Reads what the user typed for one setting, by its kind. An empty entry is "empty", which keeps the base value. */
function readInput(setting: ModelLabSettingView, text: string): { value: unknown } | { problem: string } | null {
  if (setting.kind === "list") {
    const entries = text.split("\n").map((line) => line.trim()).filter((line) => line !== "");
    return entries.length === 0 ? null : { value: entries };
  }
  const trimmed = text.trim();
  if (trimmed === "") return null;
  if (setting.kind === "text") return { value: trimmed };
  if (setting.kind === "integer") {
    return /^-?\d+$/.test(trimmed) ? { value: Number(trimmed) } : { problem: "Enter a whole number." };
  }
  if (setting.kind === "number") {
    const number = Number(trimmed);
    return /^-?\d+(\.\d+)?$/.test(trimmed) && Number.isFinite(number) ? { value: number } : { problem: "Enter a number." };
  }
  return { problem: "This setting cannot be changed here." };
}

/** Whether a typed value is the same as the base value, so nothing needs sending. */
export function sameAsBase(setting: ModelLabSettingView, typed: unknown, base: unknown): boolean {
  if (base === undefined || base === null) return false;
  if (setting.kind === "list") {
    return Array.isArray(base) && base.length === (typed as string[]).length && base.every((entry, index) => String(entry) === (typed as string[])[index]);
  }
  if (setting.kind === "number" || setting.kind === "integer") {
    return typeof base !== "boolean" && Number(base) === typed;
  }
  return String(base) === String(typed);
}

/** The state of one setting for what the user typed against the base model. */
export function rowState(setting: ModelLabSettingView, text: string, base: unknown): RowState {
  const read = readInput(setting, text);
  if (read === null) return { kind: "empty" };
  if ("problem" in read) return { kind: "invalid", problem: read.problem };
  if (sameAsBase(setting, read.value, base)) return { kind: "same" };
  return { kind: "changed", value: read.value };
}

/** Every setting of the base model as a row, in the order the backend lists them. */
export function buildRows(base: ModelLabBase, inputs: Record<string, string>): SettingRow[] {
  return base.settings.map((setting) => {
    const value = baseValueOf(base, setting);
    const badge = planBadge(setting);
    return {
      setting,
      base: formatValue(value),
      input: inputs[setting.name] ?? "",
      state: rowState(setting, inputs[setting.name] ?? "", value),
      badge: badge.text,
      reachesPlanRuns: setting.affectsPlanRuns,
    };
  });
}

/** The rows the user changed, so only those are sent. */
export function changedRows(rows: SettingRow[]): SettingRow[] {
  return rows.filter((row) => row.state.kind === "changed");
}

/** Whether any row holds a value the form cannot send. */
export function hasProblem(rows: SettingRow[]): boolean {
  return rows.some((row) => row.state.kind === "invalid");
}

/** The name the variant gets on the machine: the typed name with the lab- prefix added when it is missing. */
export function fullVariantName(input: string): string {
  const trimmed = input.trim();
  return trimmed.startsWith(VARIANT_PREFIX) ? trimmed : VARIANT_PREFIX + trimmed;
}

/** Why a variant name cannot be used, or null when it can. */
export function variantNameProblem(input: string): string | null {
  if (input.trim() === "") return "Enter a name for the variant.";
  return VARIANT_NAME.test(fullVariantName(input))
    ? null
    : "Use lowercase letters, digits, dots, hyphens or underscores, and an optional :tag.";
}

/**
 * The create request for a variant. Only changed settings go in `parameters`, and the system prompt goes in `system`
 * only when it changed. Returns null when the form cannot be sent yet.
 */
export function buildCreateRequest(args: {
  node: string;
  baseModel: string;
  name: string;
  rows: SettingRow[];
}): ModelLabVariantRequest | null {
  if (!args.node || !args.baseModel || variantNameProblem(args.name) !== null || hasProblem(args.rows)) return null;
  const parameters: Record<string, unknown> = {};
  let system: string | undefined;
  for (const row of changedRows(args.rows)) {
    if (row.state.kind !== "changed") continue;
    if (row.setting.kind === "text") system = String(row.state.value);
    else parameters[row.setting.name] = row.state.value;
  }
  const request: ModelLabVariantRequest = { node: args.node, baseModel: args.baseModel, name: args.name.trim(), parameters };
  if (system !== undefined) request.system = system;
  return request;
}

/** Each stored parameter as "name value", for the variant list. */
export function describeParameters(parameters: Record<string, unknown>): string[] {
  return Object.entries(parameters).map(([name, value]) => `${name} ${formatValue(value)}`);
}

/** The label and tone for whether a model can use tools. */
export function toolsBadge(supported: boolean): { text: string; tone: "green" | "plain" } {
  return supported ? { text: "Tools supported", tone: "green" } : { text: "No tools", tone: "plain" };
}

/** A duration in seconds as the page shows it: "45 s", "2 min 5 s" or "1 h 3 min". Null when there is no number. */
export function elapsedText(seconds: number | null | undefined): string | null {
  if (seconds === null || seconds === undefined || !Number.isFinite(seconds) || seconds < 0) return null;
  const whole = Math.floor(seconds);
  if (whole < 60) return `${whole} s`;
  const minutes = Math.floor(whole / 60);
  if (minutes < 60) return `${minutes} min ${whole % 60} s`;
  return `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
}

/** The reason the lab is busy, or null when it is free (or the status is not known, as on an older backend). */
export function labBusyReason(status: ModelLabStatus | null): string | null {
  if (status === null || !status.busy) return null;
  return status.reason !== null && status.reason.trim() !== "" ? status.reason : "The lab is busy with another job.";
}
