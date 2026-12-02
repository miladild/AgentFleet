// Checks on data that came from the backend as unknown JSON. Kept free of the vscode module so they can be tested with
// plain Node (see test/guards.test.js). A row that fails its check is skipped by its caller, not fatal.
import type { PlanSummaryWire, SessionSummary } from "./wire";

/** Whether a value is an object (an array counts), so its fields can be read. null is not. */
export function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

// The plan statuses the backend writes. A row with any other status is not a plan the extension knows how to show.
const PLAN_STATUSES: readonly string[] = ["awaiting-approval", "approved", "running", "blocked", "done", "rejected"];

/** Whether a value is a row of the backend's plan list. A row without its required fields, or with an unknown status, is not. */
export function isPlanSummary(value: unknown): value is PlanSummaryWire {
  return (
    isObject(value) &&
    typeof value.id === "string" &&
    typeof value.title === "string" &&
    typeof value.status === "string" &&
    PLAN_STATUSES.includes(value.status) &&
    typeof value.stepsDone === "number" &&
    typeof value.stepsTotal === "number" &&
    (value.stepsParked === undefined || typeof value.stepsParked === "number") &&
    typeof value.updatedUtc === "string"
  );
}

/** Whether a value is a row of the backend's sessions list. */
export function isSessionSummary(value: unknown): value is SessionSummary {
  return (
    isObject(value) &&
    typeof value.id === "string" &&
    typeof value.title === "string" &&
    typeof value.updatedAtUtc === "string" &&
    typeof value.messageCount === "number"
  );
}

/** Whether a value is one entry of the backend's fleet tool list: a named tool with a description and an input schema. */
export function isFleetMcpToolRow(value: unknown): value is { source: string; description: string; inputSchema: object } {
  return (
    isObject(value) &&
    typeof value.source === "string" &&
    typeof value.description === "string" &&
    isObject(value.inputSchema)
  );
}
