import { useCallback, useEffect, useState } from "react";
import { getJson } from "../shared/apiClient";
import type { FitLatestResult } from "./fitPresentation";

/** Loads the last context-fit measurement for a machine. */
export function useFitLatest(nodeName: string) {
  const [latest, setLatest] = useState<FitLatestResult | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const loadLatest = useCallback(async () => {
    const result = await getJson<FitLatestResult>(`/api/lab/fit/latest?node=${encodeURIComponent(nodeName)}`);
    if (result.status === 404) {
      setLatest(null);
      setLoadError(null);
      return;
    }
    if (!result.ok) {
      setLoadError("Could not load the last context-fit measurement.");
      return;
    }
    setLatest(result.data);
    setLoadError(null);
  }, [nodeName]);

  useEffect(() => {
    void loadLatest();
  }, [loadLatest]);

  return { latest, loadError, setLoadError, loadLatest };
}
