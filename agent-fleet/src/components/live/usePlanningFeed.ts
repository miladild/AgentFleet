import { useEffect, useState } from "react";
import type { LiveEvent, LiveNode } from "./useLiveFeed";
import { getResponse } from "../shared/apiClient";
import { startChainedPolling } from "../shared/pollingLoop";
import { mergeEvents, nextAfter } from "./liveFeedModel";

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

  useEffect(() => {
    let after = 0;
    let turnStart = 0;
    let live = true;

    const poll = async (isCurrent: () => boolean) => {
      try {
        const res = await getResponse(`/api/live/planning/${contextId}?after=${after}`, { cache: "no-store" });
        const data = await res.json();
        if (!isCurrent()) return;
        if (!res.ok) {
          setError(data.error ?? "Could not load the conversation.");
          return;
        }
        setError(null);
        const turn: Turn | null = data.turn;
        // A new turn starts a new picture.
        if (turn && turn.startId !== turnStart) {
          turnStart = turn.startId;
          setEvents([]);
        }
        setFeed({ context: data.context, turn, nodes: data.nodes ?? [] });
        const fresh: LiveEvent[] = data.events ?? [];
        if (fresh.length > 0) {
          after = nextAfter(after, fresh);
          setEvents((current) => mergeEvents(current, fresh, MAX_EVENTS));
        }
        live = !!turn && !turn.ended && !turn.planId;
      } catch {
        if (isCurrent()) setError("Could not reach the web server.");
      }
    };

    // Two seconds while the machine works out the plan, fifteen once it has answered.
    return startChainedPolling(async (isCurrent) => {
      await poll(isCurrent);
      return live ? 2000 : 15000;
    }, { pauseWhenHidden: true });
  }, [contextId]);

  return { feed, events, error };
}

