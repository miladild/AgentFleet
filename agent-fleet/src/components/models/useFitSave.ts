import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import type { FitLatestResult } from "./fitPresentation";

type FitSaveOptions = {
  nodeName: string;
  model: string;
  version: string;
  latest: FitLatestResult | null;
  onContextSaved: (contextLength: number, version: string) => void;
  onReload: () => void;
};

/** Saves the suggested context length to the machine's configuration. */
export function useFitSave({ nodeName, model, version, latest, onContextSaved, onReload }: FitSaveOptions) {
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saveConflict, setSaveConflict] = useState(false);
  const [saving, setSaving] = useState(false);

  async function saveRecommendation() {
    if (!latest || latest.recommendation.context === null || latest.stale || latest.model !== model) return;
    setSaveError(null);
    setSaveConflict(false);
    setSaving(true);
    try {
      const response = await sendJson(`/api/fleet-config/nodes/${encodeURIComponent(nodeName)}/context`, "PATCH", {
        contextLength: latest.recommendation.context,
        ifVersion: version,
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) {
        setSaveError(data.reason ?? "The context setting could not be saved.");
        setSaveConflict(response.status === 409);
        return;
      }
      onContextSaved(latest.recommendation.context, data.version);
    } catch {
      setSaveError("Could not reach the backend to save the context setting.");
    } finally {
      setSaving(false);
    }
  }

  return { saveError, saveConflict, saving, saveRecommendation, reload: onReload };
}

/** What useFitSave returns: the save state, the save action and a reload action. */
export type FitSave = ReturnType<typeof useFitSave>;
