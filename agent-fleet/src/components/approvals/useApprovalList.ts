"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { sortApprovals, type PendingApproval } from "./approvalPresentation";
import { getJson } from "../shared/apiClient";

const POLL_MS = 2000;
const TICK_MS = 1000;
// A request that never returns would stop every later poll, or leave an answer hidden with no message, so each gives up.
export const REQUEST_TIMEOUT_MS = 10000;

// A waiting request as this page holds it: when it runs out on this browser's clock, so the countdown can run between polls.
export type Shown = PendingApproval & { dueAtMs: number };

/**
 * The waiting requests, read every two seconds while the tab is visible and once when it comes back. The clock ticks
 * every second while there are requests, so each countdown runs between polls.
 */
export function useApprovalList() {
  const [items, setItems] = useState<Shown[]>([]);
  const [now, setNow] = useState(() => Date.now());
  // Requests the user has answered. A poll that was already on its way can still list one, so it stays hidden until a
  // poll no longer lists it.
  const answered = useRef(new Set<string>());

  const load = useCallback(async () => {
    try {
      const answer = await getJson<unknown>("/api/approvals", { signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS) });
      if (!answer.ok) return;
      const data = answer.data;
      const received = Date.now();
      const pending = Array.isArray(data) ? (data as PendingApproval[]) : [];
      const listed = new Set(pending.map((item) => item.id));
      for (const id of answered.current) {
        if (!listed.has(id)) answered.current.delete(id);
      }
      setNow(received);
      setItems(sortApprovals(
        pending
          .filter((item) => !answered.current.has(item.id))
          .map((item) => ({ ...item, dueAtMs: received + item.secondsLeft * 1000 })),
      ));
    } catch {
      // Keep the cards as they are; the next poll tries again.
    }
  }, []);

  usePollWhileVisible(load);

  const hasItems = items.length > 0;
  useEffect(() => {
    if (!hasItems) return;
    const timer = setInterval(() => setNow(Date.now()), TICK_MS);
    return () => clearInterval(timer);
  }, [hasItems]);

  return { items, setItems, now, answered, load };
}

/** Runs the load now and then every POLL_MS while the tab is visible; a hidden tab stops, and coming back reads at once. */
function usePollWhileVisible(load: () => Promise<void>) {
  useEffect(() => {
    let stopped = false;
    let running = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const poll = async () => {
      clearTimeout(timer);
      if (stopped || running || document.hidden) return;
      running = true;
      await load();
      running = false;
      if (!stopped && !document.hidden) timer = setTimeout(poll, POLL_MS);
    };
    const onVisibilityChange = () => {
      if (document.hidden) clearTimeout(timer);
      else void poll();
    };
    document.addEventListener("visibilitychange", onVisibilityChange);
    void poll();
    return () => {
      stopped = true;
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", onVisibilityChange);
    };
  }, [load]);
}
