import type { WeeklyStatus } from "@/wire/setup";
import { lastRunLine, measuredLine, nextWindowLine, regressionLine } from "./weeklyPresentation";

/** The measurement's next window, its last complete run, and each worker's last measurement. */
export function WeeklyStatusPanel({ status, statusError }: { status: WeeklyStatus | null; statusError: string | null }) {
  const clock = { now: new Date() };
  return (
    <div className="bg-neutral-800/50 border border-neutral-800 rounded-md p-3 space-y-2">
      <h4 className="text-xs uppercase tracking-wide text-neutral-500">Status</h4>
      {statusError ? (
        <p className="text-xs text-red-300">{statusError}</p>
      ) : status === null ? (
        <p className="text-xs text-neutral-500">Loading the status...</p>
      ) : (
        <>
          <p className="text-xs text-neutral-300">{nextWindowLine(status, clock)}</p>
          <p className="text-xs text-neutral-300">{lastRunLine(status.lastRunUtc, clock)}</p>
          <WeeklyNodeList nodes={status.nodes ?? []} clock={clock} />
        </>
      )}
    </div>
  );
}

function WeeklyNodeList({ nodes, clock }: { nodes: WeeklyStatus["nodes"]; clock: { now: Date } }) {
  if (nodes.length === 0) return <p className="text-xs text-neutral-500">There are no worker machines to measure.</p>;
  return (
    <ul className="space-y-2">
      {nodes.map((node) => (
        <li key={node.name} className="space-y-0.5">
          <p className="text-xs text-neutral-200">
            <span className="font-mono">{node.name}</span> <span className="text-neutral-500">{node.model}</span>
          </p>
          <p className="text-[11px] text-neutral-400">{measuredLine(node.lastMeasuredUtc, clock)}</p>
          {node.regression && <p className="text-[11px] text-amber-200">{regressionLine(node.regression, clock)}</p>}
        </li>
      ))}
    </ul>
  );
}
