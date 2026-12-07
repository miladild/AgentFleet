"use client";

import { useEffect, useState } from "react";
import { LivePlanning } from "./LivePlanning";
import { LiveRun } from "./LiveRun";
import { LiveThemeSwitch } from "./LiveThemeSwitch";
import { type LiveCurrent } from "./liveCurrent";
import { getResponse } from "../shared/apiClient";
import { startChainedPolling } from "../shared/pollingLoop";
import { PlanList } from "./LivePlanList";

/**
 * /live: follows the fleet. A plan running, else a plan being worked out (the strongest machine reading the code), else
 * one waiting for approval, else the newest; when that changes, the page changes with it. With ?context= it follows
 * one conversation (the VS Code chat that asked for the plan); with ?pick it lists the plans instead.
 */
export function LiveFollow() {
  const [mode, setMode] = useState<{ context: string | null; pick: boolean } | null>(null);
  const [current, setCurrent] = useState<LiveCurrent | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const params = new URLSearchParams(window.location.search);
    setMode({ context: params.get("context"), pick: params.get("pick") !== null });
  }, []);

  useEffect(() => {
    if (!mode || mode.pick) return;
    // Reads the current target every four seconds. It does not wait for an earlier read when the tab comes back.
    return startChainedPolling(async (isCurrent) => {
      try {
        const query = mode.context ? `?context=${encodeURIComponent(mode.context)}` : "";
        const res = await getResponse(`/api/live/current${query}`, { cache: "no-store" });
        const next: LiveCurrent = await res.json();
        if (!isCurrent()) return;
        setError(null);
        // Only a different target swaps the view; the same one keeps its own feed running.
        setCurrent((previous) => (previous && sameTarget(previous, next) ? previous : next));
      } catch {
        if (isCurrent()) setError("Could not reach the web server.");
      }
      return 4000;
    }, { pauseWhenHidden: true, guardInFlight: false });
  }, [mode]);

  if (mode && !mode.pick && current?.kind === "plan") return <LiveRun key={current.planId} planId={current.planId} following />;
  if (mode && !mode.pick && current?.kind === "planning") return <LivePlanning key={current.contextId} contextId={current.contextId} following />;
  if (!mode || (!mode.pick && current === null)) {
    return (
      <div className="live-root" style={{ gridTemplateRows: "auto minmax(0, 1fr)" }}>
        <div className="live-bar">
          <a className="mod logo" href="/">◢ FLEET</a>
          <span className="mod title" />
          <LiveThemeSwitch />
        </div>
        <div className="live-empty">
          <span className={error ? undefined : "live-glow-text"} style={error ? { color: "var(--red)" } : undefined}>
            {error ?? "looking for what the fleet is doing…"}
          </span>
        </div>
      </div>
    );
  }
  return <PlanList />;
}

function sameTarget(a: LiveCurrent, b: LiveCurrent) {
  if (a.kind === "plan" && b.kind === "plan") return a.planId === b.planId;
  if (a.kind === "planning" && b.kind === "planning") return a.contextId === b.contextId;
  return a.kind === b.kind;
}

