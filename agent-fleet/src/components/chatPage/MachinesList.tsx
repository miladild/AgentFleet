"use client";

import type { FleetStatus } from "@/wire/live";
import { formatTime } from "../shared/textFormat";
import { statusTone, TURNED_OFF_HINT, type StatusTone } from "../shared/visionPresentation";
import { cx } from "../ui/cx";
import { useFleetStatus } from "./fleetStatusStore";

type Node = FleetStatus["nodes"][number];

/** The class of a machine's status dot for its tone (colours are in fleet.css). */
export function fleetDotClass(tone: StatusTone): string {
  return `fleet-dot fleet-dot-${tone}`;
}

/** What a machine is doing or why it is not answering, in words. */
function stateText(node: Node, tone: StatusTone): string {
  if (tone === "off") return "Turned off by its setting";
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
      {status.nodes.map((node) => {
        const tone = statusTone(node);
        return (
          <div key={node.name} className="fleet-machine">
            <span className={fleetDotClass(tone)} aria-hidden="true" />
            <span className="fleet-machine-name" title={node.name}>{node.name}</span>
            <span className="fleet-machine-model" title={node.model}>{node.model}</span>
            <p
              className={cx(
                "fleet-machine-state",
                tone === "ready" && "fleet-machine-state-ready",
                tone === "down" && "fleet-machine-state-down",
              )}
              title={tone === "off" ? TURNED_OFF_HINT : undefined}
            >
              {stateText(node, tone)}
            </p>
            {/* Only a machine that is down carries a diagnosis: the cause in words, and what the health check last tried. */}
            {node.diagnosis && (
              <p className="fleet-machine-diagnosis">
                {node.diagnosis.detail} Last try {formatTime(node.diagnosis.lastAttemptUtc)}: {node.diagnosis.lastAttempt}
              </p>
            )}
          </div>
        );
      })}
    </section>
  );
}
