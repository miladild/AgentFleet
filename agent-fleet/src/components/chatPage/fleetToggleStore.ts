"use client";

import { useEffect } from "react";
import type { FleetMode } from "@/wire/live";
import { getResponse, sendJson } from "../shared/apiClient";
import { createStore, useStore } from "../shared/store";

// The two fleet-wide switches. They are shared state because a layout may offer the same switch in two places.
type Switch<T> = { value: T | null; pending: boolean };

const hubMode = createStore<Switch<FleetMode>>({ value: null, pending: false });
const planMode = createStore<Switch<boolean>>({ value: null, pending: false });

/** Reads both switches from the backend. Mounted once, by the page. */
export function useFleetToggleSource() {
  useEffect(() => {
    getResponse("/api/fleet-mode")
      .then((res) => res.json())
      .then((data) => hubMode.set({ value: data.mode, pending: false }))
      .catch(() => hubMode.set({ value: null, pending: false }));
    getResponse("/api/plan-mode")
      .then((res) => res.json())
      .then((data) => planMode.set({ value: data.enabled, pending: false }))
      .catch(() => planMode.set({ value: null, pending: false }));
  }, []);
}

/** The hub mode the fleet is in, and a way to change it. The value shown is always the one the backend answered. */
export function useHubMode() {
  const { value: mode, pending } = useStore(hubMode);

  async function setMode(next: FleetMode) {
    if (!mode || pending || next === mode) return;
    hubMode.set({ value: mode, pending: true });
    try {
      const res = await sendJson("/api/fleet-mode", "POST", { mode: next });
      const data = await res.json();
      hubMode.set({ value: data.mode, pending: false });
    } finally {
      hubMode.set((current) => ({ ...current, pending: false }));
    }
  }

  return { mode, pending, setMode };
}

/** Whether plan mode is on, and a way to flip it. */
export function usePlanMode() {
  const { value: enabled, pending } = useStore(planMode);

  async function toggle() {
    if (enabled === null || pending) return;
    planMode.set({ value: enabled, pending: true });
    try {
      const res = await sendJson("/api/plan-mode", "POST", { enabled: !enabled });
      const data = await res.json();
      planMode.set({ value: data.enabled, pending: false });
    } finally {
      planMode.set((current) => ({ ...current, pending: false }));
    }
  }

  return { enabled, pending, toggle };
}
