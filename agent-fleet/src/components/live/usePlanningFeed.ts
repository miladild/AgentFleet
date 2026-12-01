import { useEffect, useState } from "react";
import type { LiveEvent, LiveNode } from "./useLiveFeed";
import { getResponse } from "../shared/apiClient";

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
    let stopped = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let after = 0;
    let turnStart = 0;
    let inFlight = false;
    let live = true;

    const schedule = () => {
      clearTimeout(timer);
      if (!stopped && !document.hidden) timer = setTimeout(tick, live ? 2000 : 15000);
    };
    const tick = async () => {
      if (stopped || inFlight || document.hidden) return;
      inFlight = true;
      try {
        const res = await getResponse(`/api/live/planning/${contextId}?after=${after}`, { cache: "no-store" });
        const data = await res.json();
        if (stopped) return;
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
          after = Math.max(after, ...fresh.map((event) => event.id));
          setEvents((current) => {
            const seen = new Set(current.map((event) => event.id));
            const merged = [...current, ...fresh.filter((event) => !seen.has(event.id))];
            return merged.length > MAX_EVENTS ? merged.slice(merged.length - MAX_EVENTS) : merged;
          });
        }
        live = !!turn && !turn.ended && !turn.planId;
      } catch {
        if (!stopped) setError("Could not reach the web server.");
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
  }, [contextId]);

  return { feed, events, error };
}

