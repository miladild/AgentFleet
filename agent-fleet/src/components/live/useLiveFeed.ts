"use client";

import { useEffect, useMemo, useState } from "react";
import { LIVE_STATUSES } from "@/wire/plan";
import type { LiveEvent, LiveNode } from "@/wire/live";
import { MAX_EVENTS, buildLog, buildStepActivity, mergeEvents, nextAfter, type LivePlan } from "./liveFeedModel";
import { getResponse } from "../shared/apiClient";
import { startChainedPolling } from "../shared/pollingLoop";

export { RUNG_NAME } from "./liveFeedModel";
export type { LivePlan, LogLine, StepActivity } from "./liveFeedModel";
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
    let after = 0;
    let live = true;
    setPlan(null);
    setEvents([]);

    const poll = async (isCurrent: () => boolean) => {
      try {
        const res = await getResponse(`/api/live/${planId}?after=${after}`, { cache: "no-store" });
        const data = await res.json();
        if (!isCurrent()) return;
        if (!res.ok) {
          setError(data.error ?? "Could not load the plan.");
          setConnected(false);
        } else {
          setError(null);
          setConnected(true);
          setPlan(data.plan);
          setNodes(data.nodes ?? []);
          const fresh: LiveEvent[] = data.events ?? [];
          after = nextAfter(Math.max(after, Number(data.nextAfter) || 0), fresh);
          if (fresh.length > 0) setEvents((current) => mergeEvents(current, fresh, MAX_EVENTS));
          live = LIVE_STATUSES.has(data.plan.status);
        }
      } catch {
        if (isCurrent()) {
          setConnected(false);
          setError("Could not reach the web server.");
        }
      }
    };

    // Two seconds while the plan can still change, fifteen once it cannot.
    return startChainedPolling(async (isCurrent) => {
      await poll(isCurrent);
      return live ? 2000 : 15000;
    }, { pauseWhenHidden: true });
  }, [planId]);

  // What each step's machine is doing: the machine that took its latest model call, and its latest tool call.
  const activity = useMemo(() => buildStepActivity(events, plan?.events), [events, plan?.events]);

  const log = useMemo(() => buildLog(events, plan?.events), [events, plan?.events]);

  return { plan, nodes, events, activity, log, error, connected };
}
