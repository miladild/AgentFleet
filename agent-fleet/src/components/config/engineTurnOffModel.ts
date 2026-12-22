import type { EngineTurnOffItem, EngineTurnOffOutcome, EngineTurnOffReport } from "@/wire/config";

/** How often the Config panel asks how the turn-off is going, and how many times before it stops asking. */
export const ENGINE_TURN_OFF_POLL_MS = 1000;
export const ENGINE_TURN_OFF_POLL_LIMIT = 45;

/** One line of the turn-off note: its text and how it is shown. */
export type TurnOffLine = { text: string; tone: "ok" | "muted" | "warn" };

const OUTCOMES: readonly EngineTurnOffOutcome[] = ["turnedOff", "nothing", "skipped", "failed"];

function isItem(value: unknown): value is EngineTurnOffItem {
  if (typeof value !== "object" || value === null) return false;
  const item = value as Record<string, unknown>;
  return typeof item.engine === "string" && typeof item.message === "string" && OUTCOMES.includes(item.outcome as EngineTurnOffOutcome);
}

/** The report in a save's answer or a poll's answer, or null when there is none or it is not in the expected shape. */
export function readTurnOffReport(value: unknown): EngineTurnOffReport | null {
  if (typeof value !== "object" || value === null) return null;
  const report = value as Record<string, unknown>;
  if (typeof report.id !== "number" || (report.state !== "running" && report.state !== "done") || !Array.isArray(report.items)) return null;
  return { id: report.id, state: report.state, items: report.items.filter(isItem) };
}

/**
 * What to do with a poll's answer while waiting for the report with this id: show it and stop ("done"), keep asking ("wait"),
 * or stop because a newer save started its own turn-off, or the backend no longer has one ("gone").
 */
export function pollStep(waitingFor: number, received: EngineTurnOffReport | null): "done" | "wait" | "gone" {
  if (received === null || received.id > waitingFor) return "gone";
  if (received.id < waitingFor) return "wait";
  return received.state === "done" ? "done" : "wait";
}

/** The note's lines: one while the engines are being turned off, then one per engine. Nothing for no report. */
export function turnOffLines(report: EngineTurnOffReport | null): TurnOffLine[] {
  if (report === null) return [];
  if (report.state === "running") return [{ text: "Turning off the engines this switch left unused...", tone: "muted" }];
  return report.items.map((item) => ({
    text: item.message,
    tone: item.outcome === "turnedOff" ? "ok" : item.outcome === "failed" ? "warn" : "muted",
  }));
}

/** The note when the panel gave up waiting: the backend keeps going, and its log has the outcome. */
export const TURN_OFF_STILL_RUNNING: TurnOffLine = {
  text: "Still turning off the engines this switch left unused; the backend's log will show how it went.",
  tone: "muted",
};
