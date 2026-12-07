import type { Plan } from "@/wire/plan";

/** The choices made on the plan card before approving it. A null choice keeps the plan's own setting. */
export type ApprovalChoices = {
  exportToProject: boolean;
  recoveryChoice: string | null;
  healChoice: string | null;
  retryChoice: number | null;
  reviewChoice: string | null;
};

/** The body of the approve request: each choice, else the plan's own setting, else the default. */
export function approvalBody(choices: ApprovalChoices, plan: Plan | null) {
  return {
    exportToProject: choices.exportToProject,
    recoveryScope: choices.recoveryChoice ?? plan?.recoveryScope ?? "allow-hub-rescue",
    healChecks: choices.healChoice ?? plan?.healChecks ?? "auto",
    autoRetries: choices.retryChoice ?? plan?.autoRetries ?? 2,
    review: choices.reviewChoice ?? plan?.review ?? "off",
  };
}

/**
 * The note the chat gets when a plan is approved. The marker keeps a later question in this conversation tied to the plan.
 * Approving starts the plan runner on the backend, which carries the plan out in the background: there is no chat turn to
 * resume, so the note points at the plan card, which shows the progress.
 */
export function approvedNote(planId: string, approved: Plan | null): string {
  return `Plan approved [plan:${planId}]. It is running in the background: each step is checked before the next one starts, and the plan card above shows how far it has got.${approved?.exportedPlanPath ? ` A Markdown copy is saved at ${approved.exportedPlanPath}.` : ""}`;
}
