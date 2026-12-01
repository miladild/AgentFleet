import { useEffect, useState } from "react";
import { getJson } from "../shared/apiClient";
import type { WorkScorecards } from "./workPresentation";

/** Loads the last seven days of plan work for the work line in the fit panel. */
export function useFitWork() {
  const [work, setWork] = useState<WorkScorecards | null>(null);
  const [workError, setWorkError] = useState(false);

  useEffect(() => {
    let active = true;
    void getJson<WorkScorecards>("/api/lab/scorecards?days=7").then((result) => {
      if (!active) return;
      if (result.ok) {
        setWork(result.data);
        setWorkError(false);
      } else {
        setWorkError(true);
      }
    });
    return () => { active = false; };
  }, []);

  return { work, workError };
}
