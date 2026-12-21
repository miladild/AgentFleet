"use client";

import { useEffect, useMemo, useState } from "react";
import type { LiveEvent, LiveNode } from "@/wire/live";
import { MAX_EVENTS, buildLog, buildStepActivity, mergeEvents, nextAfter, type LivePlan } from "./liveFeedModel";
import {
  PLAN_ACTED_EVENT,
  PLAN_GONE,
  isUnchangedAnswer,
  markFrom,
  planPollDelay,
  readFailure,
  retryDelay,
  serverOffset,
  withHeldRunLog,
} from "./liveFeedPolicy";
import { getResponse } from "../shared/apiClient";
import { startChainedPolling } from "../shared/pollingLoop";
import { shareEqual } from "../shared/shareEqual";

export { RUNG_NAME } from "./liveFeedModel";
export type { LivePlan, LogLine, StepActivity } from "./liveFeedModel";
/**
 * Follows one plan for the live view: a single request every two seconds while the plan runs (slower while it waits
 * for a person or once it cannot change), none while the tab is hidden, and only the record's new events (and the run
 * log only when it changed) each time.
 */
export function useLiveFeed(planId: string) {
  const [plan, setPlan] = useState<LivePlan | null>(null);
  const [events, setEvents] = useState<LiveEvent[]>([]);
  const [nodes, setNodes] = useState<LiveNode[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [connected, setConnected] = useState(false);
  // Server time minus browser time, from the last answer: for timers drawn against the server's timestamps.
  const [serverOffsetMs, setServerOffsetMs] = useState(0);

  useEffect(() => {
    let after = 0;
    let failures = 0;
    // Answers in a row that brought nothing new.
    let quiet = 0;
    // The mark of the run log held, sent so the server can leave it out while it has not changed.
    let seen = "";
    // The mark of the answer held, and the plan status it carried: sent back so an unchanged answer is only a mark.
    // Both are dropped with the state they describe (a plan that is gone), so nothing stale is ever matched.
    let mark = "";
    let status = "";
    setPlan(null);
    setEvents([]);
    setNodes([]);
    setError(null);
    setConnected(false);

    // Two seconds while the plan runs, eight while it waits for a person (their action here wakes it), fifteen once
    // it cannot change; at once while a long record is read; longer and longer while the server does not answer;
    // never again once the plan is gone.
    const poll = async (isCurrent: () => boolean): Promise<number | undefined> => {
      try {
        const sentMark = mark;
        const query = `after=${after}${seen ? `&seen=${encodeURIComponent(seen)}` : ""}${sentMark ? `&etag=${encodeURIComponent(sentMark)}` : ""}`;
        const res = await getResponse(`/api/live/${planId}?${query}`, { cache: "no-store" });
        const data = await res.json().catch(() => null);
        if (!isCurrent()) return undefined;
        if (!res.ok) {
          const failure = readFailure(res.status, data, "Could not load the plan.");
          setError(failure.gone ? (data?.error ?? PLAN_GONE) : failure.error);
          setConnected(false);
          if (failure.gone) {
            // The plan is gone (or the id was never one): drop what is drawn and stop asking.
            seen = "";
            mark = "";
            status = "";
            setPlan(null);
            setEvents([]);
            return undefined;
          }
          return retryDelay(++failures);
        }
        failures = 0;
        setServerOffsetMs((held) => serverOffset(data.serverTime, Date.now(), held));
        setError(null);
        setConnected(true);
        if (isUnchangedAnswer(data, sentMark)) {
          // Nothing changed since the held answer: it stays as it is, and the poll waits as it would for that plan.
          quiet += 1;
          return planPollDelay(status, false, quiet);
        }
        mark = markFrom(data);
        status = typeof data.plan?.status === "string" ? data.plan.status : "";
        const unchanged = data.runLogUnchanged === true && seen !== "";
        seen = typeof data.runLog === "string" ? data.runLog : "";
        // Whatever did not change since the last answer keeps the value held, so a run that is waiting on a long model
        // call is not redrawn every two seconds, and a change in one step leaves the log and the other steps alone.
        setPlan((previous) => shareEqual(previous, withHeldRunLog(previous, data.plan as LivePlan, unchanged)));
        setNodes((previous) => shareEqual(previous, (data.nodes ?? []) as LiveNode[]));
        const fresh: LiveEvent[] = data.events ?? [];
        after = nextAfter(Math.max(after, Number(data.nextAfter) || 0), fresh);
        if (fresh.length > 0) setEvents((current) => mergeEvents(current, fresh, MAX_EVENTS));
        quiet = unchanged && fresh.length === 0 ? quiet + 1 : 0;
        return planPollDelay(data.plan.status, data.more === true, quiet);
      } catch {
        if (!isCurrent()) return undefined;
        setConnected(false);
        setError("Could not reach the web server.");
        return retryDelay(++failures);
      }
    };

    return startChainedPolling(poll, {
      pauseWhenHidden: true,
      wakeOn: typeof window === "undefined" ? undefined : { target: window, type: PLAN_ACTED_EVENT },
    });
  }, [planId]);

  // What each step's machine is doing: the machine that took its latest model call, and its latest tool call.
  const activity = useMemo(() => buildStepActivity(events, plan?.events), [events, plan?.events]);

  const log = useMemo(() => buildLog(events, plan?.events), [events, plan?.events]);

  return { plan, nodes, events, activity, log, error, connected, serverOffsetMs };
}
