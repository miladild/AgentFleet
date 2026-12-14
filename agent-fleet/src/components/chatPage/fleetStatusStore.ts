"use client";

import type { FleetStatus } from "@/wire/live";
import { getResponse } from "../shared/apiClient";
import { createStore, useStore } from "../shared/store";
import { usePolling } from "../shared/usePolling";

const store = createStore<FleetStatus | null>(null);

/** Reads the machines and the recent activity every 4 seconds. Mounted once, by the page. */
export function useFleetStatusSource() {
  usePolling(() => {
    getResponse("/api/fleet-status")
      .then((res) => res.json())
      .then((status: FleetStatus) => store.set(status))
      .catch(() => {});
  }, 4000);
}

/** The fleet's status, or null until it has been read. */
export function useFleetStatus(): FleetStatus | null {
  return useStore(store);
}
