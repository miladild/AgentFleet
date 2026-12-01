"use client";

import { useEffect, useMemo, useState } from "react";
import { LIVE_STATUSES, MAX_EVENTS, buildLog, buildStepActivity, type LiveEvent, type LiveNode, type LivePlan } from "./liveFeedModel";
import { getResponse } from "../shared/apiClient";

export { RUNG_NAME } from "./liveFeedModel";
export type { LiveEvent, LiveNode, LivePlan, LogLine, StepActivity } from "./liveFeedModel";

/**
 * Follows one plan for the live view: a single request every two seconds while the plan can still change (fifteen once
 * it cannot), none while the tab is hidden, and only the record's new events each time.
 */
export function useLiveFeed(planId: string) {
  const [plan, setPlan] = useState<LivePlan | null>(null);
  const [events, setEvents] = useState<LiveEvent[]>([]);
  const [nodes, setNodes] = useState<LiveNode[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [connected, setConnected] = useState(false);

  useEffect(() => {
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let after = 0;
    let inFlight = false;
    let live = true;
    setPlan(null);
    setEvents([]);

    const schedule = () => {
      clearTimeout(timer);
      if (!stopped && !document.hidden) timer = setTimeout(tick, live ? 2000 : 15000);
    };

    const tick = async () => {
      if (stopped || inFlight || document.hidden) return;
      inFlight = true;
      try {
        const res = await getResponse(`/api/live/${planId}?after=${after}`, { cache: "no-store" });
        const data = await res.json();
        if (stopped) return;
        if (!res.ok) {
          setError(data.error ?? "Could not load the plan.");
          setConnected(false);
        } else {
          setError(null);
          setConnected(true);
          setPlan(data.plan);
          setNodes(data.nodes ?? []);
          const fresh: LiveEvent[] = data.events ?? [];
          after = Math.max(after, Number(data.nextAfter) || 0);
          if (fresh.length > 0) {
            after = Math.max(after, ...fresh.map((event) => event.id));
            setEvents((current) => {
              const seen = new Set(current.map((event) => event.id));
              const merged = [...current, ...fresh.filter((event) => !seen.has(event.id))];
              return merged.length > MAX_EVENTS ? merged.slice(merged.length - MAX_EVENTS) : merged;
            });
          }
          live = LIVE_STATUSES.has(data.plan.status);
        }
      } catch {
        if (!stopped) {
          setConnected(false);
          setError("Could not reach the web server.");
        }
      } finally {
        inFlight = false;
        schedule();
      }
    };

    const onVisibility = () => {
      if (document.hidden) clearTimeout(timer);
      else tick();
    };
    document.addEventListener("visibilitychange", onVisibility);
    tick();
    return () => {
      stopped = true;
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", onVisibility);
    };
  }, [planId]);

  // What each step's machine is doing: the machine that took its latest model call, and its latest tool call.
  const activity = useMemo(() => buildStepActivity(events, plan?.events), [events, plan?.events]);

  const log = useMemo(() => buildLog(events, plan?.events), [events, plan?.events]);

  return { plan, nodes, events, activity, log, error, connected };
}
