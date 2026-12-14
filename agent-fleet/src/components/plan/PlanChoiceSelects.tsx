import type { Dispatch, SetStateAction } from "react";
import type { Plan } from "@/wire/plan";
import { runOptionsSummary, type ApprovalChoices } from "./planApprovalModel";

/**
 * The run options of a plan at approval: the recovery, broken-check, parked-step and second-opinion menus, and the
 * Markdown copy switch. They are folded behind one line that says what the approval will do. They show only while
 * the plan can still be approved.
 */
export function PlanChoiceSelects({
  plan,
  canApprove,
  busy,
  exportToProject,
  setExportToProject,
  recoveryChoice,
  setRecoveryChoice,
  healChoice,
  setHealChoice,
  retryChoice,
  setRetryChoice,
  reviewChoice,
  setReviewChoice,
}: {
  plan: Plan;
  canApprove: boolean;
  busy: boolean;
  exportToProject: boolean;
  setExportToProject: Dispatch<SetStateAction<boolean>>;
  recoveryChoice: string | null;
  setRecoveryChoice: Dispatch<SetStateAction<string | null>>;
  healChoice: string | null;
  setHealChoice: Dispatch<SetStateAction<string | null>>;
  retryChoice: number | null;
  setRetryChoice: Dispatch<SetStateAction<number | null>>;
  reviewChoice: string | null;
  setReviewChoice: Dispatch<SetStateAction<string | null>>;
}) {
  if (!canApprove) return null;
  const choices: ApprovalChoices = { exportToProject, recoveryChoice, healChoice, retryChoice, reviewChoice };
  return (
    <details className="plan-runopts">
      <summary>
        <span>Run options</span>
        <span className="plan-runopts-sum">{runOptionsSummary(choices, plan)}</span>
      </summary>
      <div className="plan-opts">
        <label>
          <span>Recovery</span>
          <select
            aria-label="Plan recovery scope"
            value={recoveryChoice ?? plan.recoveryScope ?? "allow-hub-rescue"}
            onChange={(event) => setRecoveryChoice(event.target.value)}
            disabled={busy}
            className="ui-input"
          >
            <option value="worker-only">Worker only</option>
            <option value="allow-hub-rescue">Allow hub model rescue after worker failure</option>
          </select>
        </label>
        <label>
          <span>Broken checks</span>
          <select
            aria-label="What to do with a broken check"
            value={healChoice ?? plan.healChecks ?? "auto"}
            onChange={(event) => setHealChoice(event.target.value)}
            disabled={busy}
            title="A check that cannot run or finish (never exits, does not parse in the machine's shell, names a program that is not there) is not a failing test. The fleet can change it by itself within strict rules and keeps the original, or stop and ask you."
            className="ui-input"
          >
            <option value="auto">Fix automatically</option>
            <option value="ask">Ask me first</option>
          </select>
        </label>
        <label>
          <span>Parked steps</span>
          <select
            aria-label="Automatic retries of a parked step"
            value={retryChoice ?? plan.autoRetries ?? 2}
            onChange={(event) => setRetryChoice(Number(event.target.value))}
            disabled={busy}
            title="When a step's repair ladder is spent, the fleet can give it a fresh ladder by itself, from the best state the last attempt left, before it waits for you to retry or skip it."
            className="ui-input"
          >
            <option value={0}>Wait for me</option>
            <option value={1}>Retry once by itself</option>
            <option value={2}>Retry up to 2 times by itself</option>
            <option value={3}>Retry up to 3 times by itself</option>
          </select>
        </label>
        <label>
          <span>Second opinion</span>
          <select
            aria-label="Second opinion on each step"
            value={reviewChoice ?? plan.review ?? "off"}
            onChange={(event) => setReviewChoice(event.target.value)}
            disabled={busy}
            title="A passing check only shows that the code and the tests the same model wrote agree. With this on, a model that did not write the code reads it against the step's text before the step is accepted, and sends it back if a requirement is unmet."
            className="ui-input"
          >
            <option value="auto">A second model reads each step</option>
            <option value="off">Off</option>
          </select>
        </label>
        {plan.workingDirectory && (
          <label className="plan-check">
            <input
              type="checkbox"
              checked={exportToProject}
              onChange={(event) => setExportToProject(event.target.checked)}
              disabled={busy}
            />
            Save a Markdown copy under <code>.agent-fleet/plans</code>
          </label>
        )}
      </div>
    </details>
  );
}
