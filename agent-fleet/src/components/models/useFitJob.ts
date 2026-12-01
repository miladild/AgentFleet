import { useCallback, useState } from "react";
import { getJson, sendJson } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";
import type { FitJob } from "./fitProbeModel";

type FitJobOptions = {
  nodeName: string;
  loadLatest: () => Promise<void>;
  setLoadError: (message: string | null) => void;
};

/** Tracks the measurement job: refreshes it, polls it while it runs, and stops it on request. */
export function useFitJob({ nodeName, loadLatest, setLoadError }: FitJobOptions) {
  const [jobId, setJobId] = useState<string | null>(null);
  const [job, setJob] = useState<FitJob | null>(null);

  const refreshJob = useCallback(async (id: string) => {
    const result = await getJson<FitJob[]>("/api/lab/fit");
    const jobs = result.ok ? result.data : null;
    if (!Array.isArray(jobs)) {
      setLoadError("Could not load the measurement progress.");
      return;
    }
    const next = jobs.find((candidate) => candidate.id === id) ?? null;
    setJob(next);
    if (!next) setLoadError("This measurement is no longer in the recent list.");
    else if (next.state !== "running") await loadLatest();
  }, [loadLatest, setLoadError]);

  // Checks the job every two seconds only while it runs. The timer restarts when the job or the node changes.
  usePolling(() => {
    if (jobId) void refreshJob(jobId);
  }, 2000, { enabled: jobId !== null && job?.state === "running", immediate: false, restartKey: `${jobId ?? ""}|${nodeName}` });

  async function cancel() {
    if (!jobId) return;
    setLoadError(null);
    const response = await sendJson(`/api/lab/fit/${jobId}/cancel`, "POST");
    if (!response.ok) {
      setLoadError("Could not stop the measurement.");
      return;
    }
    await refreshJob(jobId);
  }

  return { job, setJobId, refreshJob, cancel };
}
