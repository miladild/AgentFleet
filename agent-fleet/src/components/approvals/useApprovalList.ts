"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import type { PendingApproval } from "@/wire/approval";
import { sortApprovals } from "./approvalPresentation";
import { getJson } from "../shared/apiClient";
import { isRecord } from "../shared/guards.ts";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";

const POLL_MS = 2000;
const TICK_MS = 1000;
/** How long one approvals request may take. A request that never returns would stop every later poll, or leave an answer hidden with no message. */
export const REQUEST_TIMEOUT_MS = 10000;

/** A waiting request with the time it runs out on this browser's clock, so the countdown keeps running between polls. */
export type Shown = PendingApproval & { dueAtMs: number };

/**
 * A row of the approvals answer with the fields the card and the countdown read. A row without them is skipped, so one
 * bad row cannot hide the others; the extension's approval list skips the same rows.
 */
export function isPendingApproval(row: unknown): row is PendingApproval {
  return isRecord(row) && typeof row.id === "string" && typeof row.contextId === "string" &&
    typeof row.tool === "string" && typeof row.secondsLeft === "number";
}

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
      const pending = Array.isArray(data) ? data.filter(isPendingApproval) : [];
      const listed = new Set(pending.map((item) => item.id));
      for (const id of answered.current) {
        if (!listed.has(id)) answered.current.delete(id);
      }
      const shown = sortApprovals(
        pending
          .filter((item) => !answered.current.has(item.id))
          .map((item) => ({ ...item, dueAtMs: received + item.secondsLeft * 1000 })),
      );
      // With nothing waiting (the usual case) the clock and the list stay as they are, so the prompts, which every
      // page mounts, are not redrawn on each poll. The clock only drives the countdowns.
      if (shown.length > 0) setNow(received);
      setItems((current) => shareEqual(current, shown));
    } catch {
      // Keep the cards as they are; the next poll tries again.
    }
  }, []);

  useChainedPolling(async () => {
    await load();
    return POLL_MS;
  }, [load], { pauseWhenHidden: true });

  const hasItems = items.length > 0;
  useEffect(() => {
    if (!hasItems) return;
    const timer = setInterval(() => setNow(Date.now()), TICK_MS);
    return () => clearInterval(timer);
  }, [hasItems]);

  return { items, setItems, now, answered, load };
}
