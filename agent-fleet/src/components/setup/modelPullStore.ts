import { useSyncExternalStore } from "react";
import { getJson, sendJson } from "../shared/apiClient";
import { announceFleetChanged } from "./setupEvents";
import type { ModelPull } from "@/wire/setup";

// One shared poller for every download on the page: fast while something downloads, slow otherwise, off
// when nothing on the page shows downloads.
let pulls: ModelPull[] = [];
const listeners = new Set<() => void>();
let timer: ReturnType<typeof setTimeout> | null = null;

const EMPTY: ModelPull[] = [];

async function refreshPulls() {
  try {
    const res = await getJson<ModelPull[]>("/api/setup/pulls");
    if (res.ok) {
      const next = res.data;
      const finished = next.some((p) => p.state === "done" && !pulls.some((old) => old.id === p.id && old.state === "done"));
      pulls = next;
      listeners.forEach((listener) => listener());
      if (finished) announceFleetChanged();
    }
  } catch {
    // The backend is restarting; try again on the next tick.
  }
  schedule();
}

function schedule() {
  if (timer) clearTimeout(timer);
  timer = null;
  if (listeners.size === 0) return;
  timer = setTimeout(refreshPulls, pulls.some((p) => p.state === "running") ? 1000 : 5000);
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  if (listeners.size === 1) void refreshPulls();
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0 && timer) {
      clearTimeout(timer);
      timer = null;
    }
  };
}

/** The downloads on the page, kept up to date by the shared poller while any component is subscribed. */
export function usePulls(): ModelPull[] {
  return useSyncExternalStore(subscribe, () => pulls, () => EMPTY);
}

/** Starts a download; returns the backend's error message, or null when it started. */
export async function startPull(url: string, model: string): Promise<string | null> {
  const res = await sendJson("/api/setup/pull", "POST", { url, model });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) return data.error ?? `HTTP ${res.status}`;
  await refreshPulls();
  return null;
}

export async function cancelPull(id: string): Promise<void> {
  await sendJson(`/api/setup/pulls/${id}/cancel`, "POST");
  await refreshPulls();
}
