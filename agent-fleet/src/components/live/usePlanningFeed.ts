import { useEffect, useState } from "react";
import type { LiveEvent, LiveNode } from "@/wire/live";
import { getResponse } from "../shared/apiClient";
import { startChainedPolling } from "../shared/pollingLoop";
import { mergeEvents } from "./liveFeedModel";
import { CATCH_UP_MS, FAST_MS, SLOW_MS, planningCursor, readFailure, retryDelay, serverOffset } from "./liveFeedPolicy";

/** One request to the planning model, from its start to its end, with the plan it produced if it produced one. */
export type Turn = {
  startId: number;
  startedAt: string;
  lastAt: string;
  surface: string | null;
  request: string | null;
  planning: boolean;
  planId: string | null;
  ended: boolean;
  answer: string | null;
};

type Feed = { context: { id: string; title: string }; turn: Turn | null; nodes: LiveNode[] };

const MAX_EVENTS = 600;

/** Follows the strongest machine working out a plan: every two seconds while it works, fifteen once it has answered. */
export function usePlanningFeed(contextId: string) {
  const [feed, setFeed] = useState<Feed | null>(null);
  const [events, setEvents] = useState<LiveEvent[]>([]);
  const [error, setError] = useState<string | null>(null);
  // Server time minus browser time, from the last answer: for timers drawn against the server's timestamps.
  const [serverOffsetMs, setServerOffsetMs] = useState(0);

  useEffect(() => {
    let state = { after: 0, turnStart: 0 };
    let failures = 0;
    setFeed(null);
    setEvents([]);
    setError(null);

    // Two seconds while the machine works out the plan, fifteen once it has answered; at once while a backlog is read;
    // longer and longer while the server does not answer; never again once the conversation is gone.
    const poll = async (isCurrent: () => boolean): Promise<number | undefined> => {
      try {
        const res = await getResponse(`/api/live/planning/${contextId}?after=${state.after}`, { cache: "no-store" });
        const data = await res.json().catch(() => null);
        if (!isCurrent()) return undefined;
        if (!res.ok) {
          const failure = readFailure(res.status, data, "Could not load the conversation.");
          setError(failure.error);
          if (failure.gone) {
            setFeed(null);
            setEvents([]);
            return undefined;
          }
          return retryDelay(++failures);
        }
        failures = 0;
        setServerOffsetMs((held) => serverOffset(data.serverTime, Date.now(), held));
        setError(null);
        const turn: Turn | null = data.turn;
        const fresh: LiveEvent[] = data.events ?? [];
        const next = planningCursor(state, turn?.startId ?? null, fresh, Number(data.nextAfter) || 0);
        state = { after: next.after, turnStart: next.turnStart };
        // A new turn starts a new picture.
        if (next.reset) setEvents([]);
        setFeed({ context: data.context, turn, nodes: data.nodes ?? [] });
        if (next.keep.length > 0) setEvents((current) => mergeEvents(current, next.keep, MAX_EVENTS));
        if (next.reread || data.more) return CATCH_UP_MS;
        return turn && !turn.ended && !turn.planId ? FAST_MS : SLOW_MS;
      } catch {
        if (!isCurrent()) return undefined;
        setError("Could not reach the web server.");
        return retryDelay(++failures);
      }
    };

    return startChainedPolling(poll, { pauseWhenHidden: true });
  }, [contextId]);

  return { feed, events, error, serverOffsetMs };
}

