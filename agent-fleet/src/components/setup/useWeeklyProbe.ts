"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import { useJsonResource } from "../shared/useJsonResource";
import { announceFleetChanged } from "./setupApi";
import type { WeeklyProbeConfig, WeeklyStatus } from "./weeklyPresentation";

/** The weekly measurement's status from the backend, read on mount and again on demand. */
export function useWeeklyStatus() {
  const { data, error, load } = useJsonResource<WeeklyStatus>("/api/lab/weekly", {
    failure: "Could not load the weekly measurement status from the backend.",
    loadOnMount: true,
  });

  return { status: data, statusError: error, loadStatus: load };
}

/** Saves the whole weekly block. The choice shows while it is saved; a failed save puts the saved value back. */
export function useWeeklySave(
  onSaved: (settings: WeeklyProbeConfig, version: string, message: string) => void,
  loadStatus: () => Promise<void>,
) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [chosen, setChosen] = useState<WeeklyProbeConfig | null>(null);

  async function save(next: WeeklyProbeConfig) {
    setChosen(next);
    setSaving(true);
    setError(null);
    try {
      // The whole block goes, because the backend replaces it: a field left out would come back as its default.
      const res = await sendJson("/api/fleet-config", "PUT", { weeklyProbe: next });
      const data = await res.json();
      if (!res.ok) {
        setError(data.reason ?? data.error ?? "Save failed.");
        return;
      }
      const saved: WeeklyProbeConfig = data.weeklyProbe ?? next;
      onSaved(
        saved,
        typeof data.version === "string" ? data.version : "",
        saved.enabled
          ? "Saved. The workers are measured once a week, inside the window."
          : "Saved. The workers are no longer measured on a timer.",
      );
      // The weekly check in the Setup list appears only while the measurement is on, so the list is asked to load again.
      announceFleetChanged();
      void loadStatus();
    } catch {
      setError(BACKEND_UNREACHABLE);
    } finally {
      setSaving(false);
      setChosen(null);
    }
  }

  return { saving, error, chosen, save };
}
