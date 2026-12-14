"use client";

import { useFleetStatus } from "../chatPage/fleetStatusStore";

/** One line naming the machines that messages are routed across. */
export function FleetLede() {
  const status = useFleetStatus();
  return (
    <p className="fleet-home-lede">
      {status && status.nodes.length > 0
        ? `Coding agents routed across ${status.nodes.map((node) => node.name).join(", ")}.`
        : "Coding agents routed across your machines."}
    </p>
  );
}
