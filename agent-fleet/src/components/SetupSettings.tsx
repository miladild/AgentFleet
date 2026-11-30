"use client";

import { useCallback, useEffect, useState } from "react";
import { announceFleetChanged, type SetupReport } from "./setupApi";
import type { FitLatestResult } from "./fitPresentation";
import type { WeeklyProbeConfig } from "./weeklyPresentation";
import { OllamaVersions } from "./OllamaVersions";
import { WeeklyProbeSettings } from "./WeeklyProbeSettings";
import { CheckRow } from "./SetupCheckRow";
import { SetupThisComputer } from "./SetupThisComputer";
import { AREAS, isLocalAddress, tagged, type NodeLite } from "./setupModel";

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
  const [report, setReport] = useState<SetupReport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [installed, setInstalled] = useState<string[] | null>(null);
  const [measuredFit, setMeasuredFit] = useState<FitLatestResult | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await fetch("/api/setup", { cache: "no-store" });
      if (!res.ok) throw new Error();
      const data: SetupReport = await res.json();
      setReport(data);
      setError(null);
    } catch {
      setError("Could not reach the backend. If you just started the fleet, give it a few seconds.");
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
    const again = () => void load();
    window.addEventListener("fleet:changed", again);
    return () => window.removeEventListener("fleet:changed", again);
  }, [load]);

  const localNode = report ? nodes.find((node) => !node.vision && isLocalAddress(node.url, report)) : undefined;
  const localUrl = localNode?.url;

  useEffect(() => {
    if (!localNode) {
      setMeasuredFit(null);
      return;
    }
    let cancelled = false;
    fetch(`/api/lab/fit/latest?node=${encodeURIComponent(localNode.name)}`, { cache: "no-store" })
      .then((res) => (res.ok ? res.json() : null))
      .then((result: FitLatestResult | null) => !cancelled && setMeasuredFit(result))
      .catch(() => !cancelled && setMeasuredFit(null));
    return () => {
      cancelled = true;
    };
  }, [localNode?.name]);

  // What is already downloaded on this computer's machine, to offer "use it" instead of a download.
  useEffect(() => {
    if (!localUrl) return;
    let cancelled = false;
    fetch(`/api/fleet-config/models?url=${encodeURIComponent(localUrl)}`)
      .then((res) => (res.ok ? res.json() : null))
      .then((list) => !cancelled && setInstalled(list ? (list.models ?? []).map((m: { name: string }) => m.name) : null))
      .catch(() => !cancelled && setInstalled(null));
    return () => {
      cancelled = true;
    };
  }, [localUrl, report]);

  if (!report) {
    return <p className="text-sm text-neutral-500">{error ?? "Checking your fleet..."}</p>;
  }

  const problems = report.checks.filter((c) => c.status === "fail" || c.status === "warn");
  const isInstalled = (model: string) => installed?.some((m) => tagged(m) === tagged(model)) ?? false;
  const viewedRemotely = typeof window !== "undefined" && !["localhost", "127.0.0.1", "[::1]"].includes(window.location.hostname);

  async function use(model: string) {
    if (localNode && (await onUseModel(localNode.name, model))) {
      announceFleetChanged();
      void load();
    }
  }

  return (
    <div className="space-y-5">
      <div className="flex items-center gap-3">
        <div className="flex-1">
          <p className={`text-sm font-medium ${problems.some((p) => p.status === "fail") ? "text-amber-200" : "text-emerald-300"}`}>
            {problems.length === 0
              ? "Everything is set up."
              : `${problems.length} ${problems.length === 1 ? "thing needs" : "things need"} attention.`}
          </p>
          {report.firstRun && (
            <p className="text-xs text-neutral-400">Welcome. This is a new fleet: work down the list, most items have a button that does it for you.</p>
          )}
        </div>
        <button
          type="button"
          onClick={() => void load()}
          disabled={loading}
          className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50"
        >
          {loading ? "Checking..." : "Check again"}
        </button>
      </div>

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
          <div key={area.key}>
            <h3 className="text-xs uppercase tracking-wide text-neutral-500">{area.title}</h3>
            <div className="divide-y divide-neutral-800">
              {checks.map((check) => (
                <CheckRow key={check.id} check={check} onChanged={() => void load()} onOpenTab={onOpenTab} />
              ))}
              {area.key === "network" && viewedRemotely && (
                <CheckRow
                  check={{
                    id: "web-remote",
                    area: "network",
                    status: "warn",
                    title: "This page was opened from another computer",
                    detail: `The web UI answers on the network at ${window.location.host}. There is no login, so anyone who can open this page can use the fleet, including its file and command tools.`,
                    fix: "Only keep it this way on a network you trust. Without -WebOnLan (or FLEET_WEB_HOST) the web UI answers this computer only.",
                  }}
                  onChanged={() => void load()}
                  onOpenTab={onOpenTab}
                />
              )}
            </div>
          </div>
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
