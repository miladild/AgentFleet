"use client";

import type { FleetStatus } from "@/wire/live";
import { machineDotClass } from "../config/machineCardModel";
import { formatTime } from "../shared/textFormat";
import { statusTone, TURNED_OFF_HINT } from "../shared/visionPresentation";
import { cx } from "../ui/cx";
import { useFleetStatus } from "./fleetStatusStore";

type Node = FleetStatus["nodes"][number];

function nodeHint(node: Node): string {
  if (node.reason === "turned_off") return TURNED_OFF_HINT;
  if (node.ready) return "Ready to answer";
  if (node.listsModels) return "Model listed, but not answering";
  return node.reachable ? "Reachable, but model not listed" : "Not reachable";
}

/** Every machine with its model, whether it answers, and why not when it does not. */
export function MachinesList({ className }: { className?: string }) {
  const status = useFleetStatus();
  if (!status) return null;
  return (
    <section className={cx("fleet-machines", className)} aria-label="Machines">
      <h2 className="ui-heading">Machines</h2>
      {status.nodes.map((node) => (
        <div key={node.name} className="fleet-machine" title={nodeHint(node)}>
          <div className="flex items-center justify-between gap-2">
            <span className="flex items-center gap-2">
              {/* A machine switched off by its setting is neutral grey, not red: nothing is broken. */}
              <span className={`inline-block w-2 h-2 rounded-full ${machineDotClass(statusTone(node))}`} />
              <span className="font-medium capitalize">{node.name}</span>
            </span>
            <span className="truncate font-mono text-xs text-ui-muted">{node.model}</span>
          </div>
          {node.diagnosis && (
            <p className="mt-1 text-xs text-ui-muted">
              {node.diagnosis.detail} Last try {formatTime(node.diagnosis.lastAttemptUtc)}: {node.diagnosis.lastAttempt}
            </p>
          )}
        </div>
      ))}
    </section>
  );
}
