import { Button } from "../ui/Button";
import type { Plan } from "@/wire/plan";

/**
 * The approve, stop and reject controls of a plan card, with the hint and any error of the last action.
 * Each control shows only in the plan states where its action applies.
 */
export function PlanActionButtons({
  plan,
  canApprove,
  canStop,
  busy,
  actionError,
  approve,
  stop,
  reject,
}: {
  plan: Plan;
  canApprove: boolean;
  canStop: boolean;
  busy: boolean;
  actionError: string | null;
  approve: () => void;
  stop: () => void;
  reject: () => void;
}) {
  return (
    <>
      {canApprove && (
        <Button variant="primary" icon="play" onClick={approve} disabled={busy}>
          {plan.status === "blocked" ? "Approve and resume" : "Approve and run"}
        </Button>
      )}
      {canStop && (
        <Button variant="danger" icon="stop" onClick={stop} disabled={busy}>
          Stop
        </Button>
      )}
      {plan.status === "awaiting-approval" && (
        <Button onClick={reject} disabled={busy}>
          Reject
        </Button>
      )}
      {actionError && <span className="plan-error">{actionError}</span>}
      <span className="plan-hint">{canStop ? "Checks finish before later steps start." : "Nothing changes until you approve."}</span>
    </>
  );
}
