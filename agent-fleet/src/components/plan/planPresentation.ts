/** The label and badge classes for each plan status. */
export const STATUS_LABEL: Record<string, { text: string; className: string }> = {
  "awaiting-approval": { text: "Waiting for your approval", className: "bg-amber-500/15 text-amber-300 border-amber-500/40" },
  approved: { text: "Approved", className: "bg-sky-500/15 text-sky-300 border-sky-500/40" },
  running: { text: "Running", className: "bg-sky-500/15 text-sky-300 border-sky-500/40" },
  blocked: { text: "Blocked", className: "bg-red-500/15 text-red-300 border-red-500/40" },
  done: { text: "Done", className: "bg-emerald-500/15 text-emerald-300 border-emerald-500/40" },
  rejected: { text: "Rejected", className: "bg-neutral-700/40 text-neutral-400 border-neutral-600" },
};

/** The glyph and text colour for each step status. */
export const STEP_ICON: Record<string, { glyph: string; className: string }> = {
  pending: { glyph: "○", className: "text-neutral-500" },
  running: { glyph: "◐", className: "text-sky-400" },
  done: { glyph: "✓", className: "text-emerald-400" },
  failed: { glyph: "✗", className: "text-red-400" },
  parked: { glyph: "⏸", className: "text-amber-400" },
};

/** The statuses of a plan that is still moving (see the wire module). */
export { LIVE_STATUSES } from "@/wire/plan";

/**
 * The text colour for each run log event kind.
 * The run log falls back to a neutral colour for kinds not listed here.
 */
export const EVENT_STYLE: Record<string, string> = {
  "parallel-started": "text-violet-300",
  "parallel-fallback": "text-amber-400",
  "work-restored": "text-amber-400",
  waiting: "text-amber-400",
  "check-passed": "text-emerald-400",
  "step-done": "text-emerald-400",
  "plan-done": "text-emerald-400",
  "check-failed": "text-red-400",
  "final-validation-failed": "text-red-400",
  "model-failed": "text-red-400",
  "workspace-failed": "text-red-400",
  "attempt-timed-out": "text-red-400",
  "plan-blocked": "text-red-400",
  "run-deadline-exceeded": "text-red-400",
  "recovery-routed": "text-amber-300",
  "final-validation-started": "text-sky-300",
  "final-validation-passed": "text-emerald-400",
  "run-lease-busy": "text-amber-300",
  "retry-approved": "text-sky-300",
  "round-classified": "text-violet-300",
  "rung-changed": "text-violet-300",
  "round-rolled-back": "text-amber-400",
  "step-time-limit": "text-red-400",
  "step-parked": "text-amber-400",
  "step-retried": "text-sky-300",
  "plan-needs-attention": "text-amber-400",
  "check-healed": "text-emerald-300",
  "check-audit": "text-amber-300",
  "step-review": "text-sky-300",
  "environment-repaired": "text-emerald-300",
  "blocker-reported": "text-amber-300",
  "inference-probe-passed": "text-emerald-300",
  "workspace-reconciled": "text-sky-300",
  stopped: "text-amber-400",
};
