/** The tone class (see the ui-pill-* classes) and label for each plan status. */
export const STATUS_LABEL: Record<string, { text: string; className: string }> = {
  "awaiting-approval": { text: "Waiting for your approval", className: "ui-pill-amber" },
  approved: { text: "Approved", className: "ui-pill-blue" },
  running: { text: "Running", className: "ui-pill-blue" },
  blocked: { text: "Blocked", className: "ui-pill-red" },
  done: { text: "Done", className: "ui-pill-green" },
  rejected: { text: "Rejected", className: "" },
};

/** The glyph and colour class for each step status. */
export const STEP_ICON: Record<string, { glyph: string; className: string }> = {
  pending: { glyph: "○", className: "plan-step-pending" },
  running: { glyph: "◐", className: "plan-step-running" },
  done: { glyph: "✓", className: "plan-step-done" },
  failed: { glyph: "✗", className: "plan-step-failed" },
  parked: { glyph: "⏸", className: "plan-step-parked" },
};

/** The statuses of a plan that is still moving (see the wire module). */
export { LIVE_STATUSES } from "@/wire/plan";

/**
 * The colour class for each run log event kind (ok, bad, warn, info; see plan.css).
 * The run log falls back to the plain text colour for kinds not listed here.
 */
export const EVENT_STYLE: Record<string, string> = {
  "parallel-started": "plan-ev-info",
  "parallel-fallback": "plan-ev-warn",
  "work-restored": "plan-ev-warn",
  waiting: "plan-ev-warn",
  "check-passed": "plan-ev-ok",
  "step-done": "plan-ev-ok",
  "plan-done": "plan-ev-ok",
  "check-failed": "plan-ev-bad",
  "final-validation-failed": "plan-ev-bad",
  "model-failed": "plan-ev-bad",
  "workspace-failed": "plan-ev-bad",
  "attempt-timed-out": "plan-ev-bad",
  "plan-blocked": "plan-ev-bad",
  "run-deadline-exceeded": "plan-ev-bad",
  "recovery-routed": "plan-ev-warn",
  "final-validation-started": "plan-ev-info",
  "final-validation-passed": "plan-ev-ok",
  "run-lease-busy": "plan-ev-warn",
  "retry-approved": "plan-ev-info",
  "round-classified": "plan-ev-info",
  "rung-changed": "plan-ev-info",
  "round-rolled-back": "plan-ev-warn",
  "step-time-limit": "plan-ev-bad",
  "step-parked": "plan-ev-warn",
  "step-retried": "plan-ev-info",
  "plan-needs-attention": "plan-ev-warn",
  "check-healed": "plan-ev-ok",
  "check-audit": "plan-ev-warn",
  "step-review": "plan-ev-info",
  "fixed-tests-review": "plan-ev-info",
  "environment-repaired": "plan-ev-ok",
  "blocker-reported": "plan-ev-warn",
  "inference-probe-passed": "plan-ev-ok",
  "workspace-reconciled": "plan-ev-info",
  stopped: "plan-ev-warn",
};
