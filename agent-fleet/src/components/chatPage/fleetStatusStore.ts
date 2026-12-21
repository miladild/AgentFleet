"use client";

import type { FleetStatus } from "@/wire/live";
import { getResponse } from "../shared/apiClient";
import { shareEqual } from "../shared/shareEqual";
import { createStore, useStore } from "../shared/store";
import { usePolling } from "../shared/usePolling";

const store = createStore<FleetStatus | null>(null);

/**
 * Reads the machines and the recent activity once now. An answer that matches what is held changes nothing, so the
 * parts that show it are not drawn again.
 */
export function refreshFleetStatus(): Promise<void> {
  return getResponse("/api/fleet-status", { cache: "no-store" })
    .then((res) => res.json())
    .then((status: FleetStatus) => store.set((current) => shareEqual(current, status)))
    .catch(() => {});
}

/**
 * Reads the machines and the recent activity every 4 seconds while the tab is visible. Mounted once, by the page;
 * every part that shows the fleet's status (the Config panel's machines too) reads this one poll.
 */
export function useFleetStatusSource() {
  usePolling(() => void refreshFleetStatus(), 4000);
}

/** The fleet's status, or null until it has been read. */
export function useFleetStatus(): FleetStatus | null {
  return useStore(store);
}
