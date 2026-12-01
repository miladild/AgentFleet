"use client";

import { announceFleetChanged } from "./setupApi";
import type { WeeklyProbeConfig } from "./weeklyPresentation";
import { OllamaVersions } from "./OllamaVersions";
import { WeeklyProbeSettings } from "./WeeklyProbeSettings";
import { SetupThisComputer } from "./SetupThisComputer";
import { SetupArea, SetupHeader } from "./SetupAreas";
import { AREAS, tagged, type NodeLite } from "./setupModel";
import { useSetupLocalMachine, useSetupReport } from "./useSetupReport";

/** Whether this page was opened from another computer rather than from this one. */
function isViewedRemotely(): boolean {
  return typeof window !== "undefined" && !["localhost", "127.0.0.1", "[::1]"].includes(window.location.hostname);
}

/**
 * The Setup tab: what this computer can run, and a checklist of everything the fleet needs, each with the
 * fix, and a button where the fleet can do it itself (download a model, start Ollama).
 */
export function SetupSettings({
  nodes,
  onUseModel,
  onOpenTab,
  weeklyProbe,
  onWeeklySaved,
}: {
  nodes: NodeLite[];
  onUseModel: (nodeName: string, model: string) => Promise<boolean>;
  onOpenTab: (tab: string) => void;
  weeklyProbe: WeeklyProbeConfig;
  onWeeklySaved: (settings: WeeklyProbeConfig, version: string, message: string) => void;
}) {
  const { report, error, loading, load } = useSetupReport();
  const { localNode, installed, measuredFit } = useSetupLocalMachine(nodes, report);

  if (!report) {
    return <p className="text-sm text-neutral-500">{error ?? "Checking your fleet..."}</p>;
  }

  const problems = report.checks.filter((c) => c.status === "fail" || c.status === "warn");
  const isInstalled = (model: string) => installed?.some((m) => tagged(m) === tagged(model)) ?? false;
  const viewedRemotely = isViewedRemotely();

  async function use(model: string) {
    if (localNode && (await onUseModel(localNode.name, model))) {
      announceFleetChanged();
      void load();
    }
  }

  return (
    <div className="space-y-5">
      <SetupHeader
        problems={problems.length}
        failing={problems.some((p) => p.status === "fail")}
        firstRun={report.firstRun}
        loading={loading}
        onCheckAgain={() => void load()}
      />

      <SetupThisComputer
        report={report}
        localNode={localNode}
        installed={installed}
        isInstalled={isInstalled}
        measuredFit={measuredFit}
        use={use}
      />

      {AREAS.map((area) => {
        const checks = report.checks.filter((c) => c.area === area.key);
        if (checks.length === 0 && !(area.key === "network" && viewedRemotely)) return null;
        return (
          <SetupArea
            key={area.key}
            area={area}
            checks={checks}
            viewedRemotely={viewedRemotely}
            onChanged={() => void load()}
            onOpenTab={onOpenTab}
          />
        );
      })}

      <p className="text-[11px] text-neutral-600">
        The same checks run from a terminal with scripts/Test-Fleet.ps1. More in docs/getting-started.md and docs/troubleshooting.md.
      </p>

      <OllamaVersions />

      <WeeklyProbeSettings settings={weeklyProbe} onSaved={onWeeklySaved} />
    </div>
  );
}
