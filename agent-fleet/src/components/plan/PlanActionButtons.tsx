import type { Dispatch, SetStateAction } from "react";
import type { Plan } from "@/wire/plan";

/**
 * The approve, export, stop and reject controls of a plan card.
 * Each control shows only in the plan states where its action applies.
 */
export function PlanActionButtons({
  plan,
  canApprove,
  canStop,
  busy,
  exportToProject,
  setExportToProject,
  actionError,
  approve,
  stop,
  reject,
}: {
  plan: Plan;
  canApprove: boolean;
  canStop: boolean;
  busy: boolean;
  exportToProject: boolean;
  setExportToProject: Dispatch<SetStateAction<boolean>>;
  actionError: string | null;
  approve: () => void;
  stop: () => void;
  reject: () => void;
}) {
  return (
    <>
      {canApprove && (
        <button
          type="button"
          onClick={approve}
          disabled={busy}
          className="rounded-full px-3 py-1 text-xs font-medium bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 transition-colors disabled:opacity-50"
        >
          {plan.status === "blocked" ? "Approve and resume" : "Approve and run"}
        </button>
      )}
      {canApprove && plan.workingDirectory && (
        <label className="flex items-center gap-1.5 text-[11px] text-neutral-400">
          <input
            type="checkbox"
            checked={exportToProject}
            onChange={(event) => setExportToProject(event.target.checked)}
            disabled={busy}
            className="accent-sky-500"
          />
          Save a Markdown copy under <code className="text-neutral-300">.agent-fleet/plans</code>
        </label>
      )}
      {canStop && (
        <button
          type="button"
          onClick={stop}
          disabled={busy}
          className="rounded-full px-3 py-1 text-xs bg-red-600/15 text-red-300 border border-red-600/40 hover:bg-red-600/25 transition-colors disabled:opacity-50"
        >
          Stop
        </button>
      )}
      {plan.status === "awaiting-approval" && (
        <button
          type="button"
          onClick={reject}
          disabled={busy}
          className="rounded-full px-3 py-1 text-xs bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors disabled:opacity-50"
        >
          Reject
        </button>
      )}
      {actionError && <span className="text-xs text-red-400">{actionError}</span>}
      <span className="ml-auto text-[10px] text-neutral-600">
        {canStop ? "Checks finish before later steps start." : "Nothing changes until you approve."}
      </span>
    </>
  );
}
