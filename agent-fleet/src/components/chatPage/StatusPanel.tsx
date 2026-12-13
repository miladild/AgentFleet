import type { FleetStatus } from "@/wire/live";
import { useState } from "react";
import { ProjectFolderBar } from "@/components/chatPage/ProjectFolderBar";
import { getResponse } from "@/components/shared/apiClient";
import { usePolling } from "@/components/shared/usePolling";
import { SessionPanel } from "@/components/chatPage/SessionPanel";
import { SetupBanner } from "@/components/setup/SetupBanner";
import { formatTime } from "@/components/shared/textFormat";
import { machineDotClass } from "@/components/config/machineCardModel";
import { statusTone, TURNED_OFF_HINT } from "@/components/shared/visionPresentation";
import type { FleetMode } from "@/wire/live";
import type { LiveNode } from "@/wire/live";

function StatusDot({ node }: { node: FleetStatus["nodes"][number] }) {
  // A machine switched off by its setting is neutral grey, not red: nothing is broken.
  return <span className={`inline-block w-2 h-2 rounded-full ${machineDotClass(statusTone(node))}`} />;
}

/** The start panel: the setup banner, project folder and sessions, then the node status and recent activity, polled every 4 seconds. */
export function StatusPanel() {
  const [status, setStatus] = useState<FleetStatus | null>(null);

  usePolling(() => {
    getResponse("/api/fleet-status")
      .then((res) => res.json())
      .then(setStatus)
      .catch(() => {});
  }, 4000);

  return (
    <div className="w-full max-w-md space-y-6 text-left">
      <div className="text-center space-y-2">
        <h1 className="text-2xl font-semibold">Agent Fleet</h1>
        <p className="text-neutral-400">
          {status && status.nodes.length > 0
            ? `Coding agents routed across ${status.nodes.map((node) => node.name).join(", ")}.`
            : "Coding agents routed across your machines."}
        </p>
      </div>

      <SetupBanner />

      <ProjectFolderBar />

      <SessionPanel />

      {status && (
        <>
          <div className="space-y-2">
            <h2 className="text-xs uppercase tracking-wide text-neutral-500">Nodes</h2>
            {status.nodes.map((node) => (
              <div
                key={node.name}
                className="bg-neutral-900 border border-neutral-800 rounded-md px-3 py-2 text-sm"
                title={node.reason === "turned_off" ? TURNED_OFF_HINT : node.ready ? "Ready to answer" : node.listsModels ? "Model listed, but not answering" : node.reachable ? "Reachable, but model not listed" : "Not reachable"}
              >
                <div className="flex items-center justify-between">
                  <span className="flex items-center gap-2">
                    <StatusDot node={node} />
                    <span className="font-medium capitalize">{node.name}</span>
                  </span>
                  <span className="text-neutral-500">{node.model}</span>
                </div>
                {node.diagnosis && (
                  <p className="mt-1 text-xs text-neutral-400">
                    {node.diagnosis.detail} Last try {formatTime(node.diagnosis.lastAttemptUtc)}: {node.diagnosis.lastAttempt}
                  </p>
                )}
              </div>
            ))}
          </div>

          <div className="space-y-2">
            <h2 className="text-xs uppercase tracking-wide text-neutral-500">Recent activity</h2>
            {status.recentActivity.length === 0 ? (
              <p className="text-sm text-neutral-600">Nothing yet.</p>
            ) : (
              <div className="space-y-1 max-h-64 overflow-y-auto">
                {status.recentActivity.map((entry, i) => (
                  <div key={i} className="text-xs text-neutral-500 flex justify-between gap-2">
                    <span className="capitalize text-neutral-300">{entry.node}</span>
                    <span className="truncate">{entry.reason}</span>
                    <span>
                      {formatTime(entry.timestampUtc)}
                    </span>
                  </div>
                ))}
              </div>
            )}
          </div>
        </>
      )}
    </div>
  );
}
