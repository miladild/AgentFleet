"use client";

import { useCallback, useEffect, useState } from "react";
import { getJson, sendJson } from "../shared/apiClient";
import { announceFleetChanged } from "./setupApi";
import type { WeeklyProbeConfig, WeeklyStatus } from "./weeklyPresentation";

/** The weekly measurement's status from the backend, read on mount and again on demand. */
export function useWeeklyStatus() {
  const [status, setStatus] = useState<WeeklyStatus | null>(null);
  const [statusError, setStatusError] = useState<string | null>(null);

  const loadStatus = useCallback(async () => {
    try {
      const res = await getJson<WeeklyStatus>("/api/lab/weekly");
      if (!res.ok) throw new Error();
      setStatus(res.data);
      setStatusError(null);
    } catch {
      setStatusError("Could not load the weekly measurement status from the backend.");
    }
  }, []);

  useEffect(() => {
    void loadStatus();
  }, [loadStatus]);

  return { status, statusError, loadStatus };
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
      setError("Could not reach the backend.");
    } finally {
      setSaving(false);
      setChosen(null);
    }
  }

  return { saving, error, chosen, save };
}
