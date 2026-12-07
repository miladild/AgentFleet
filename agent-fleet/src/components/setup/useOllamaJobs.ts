import { useCallback, useEffect, useRef, useState } from "react";
import { getJson } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";
import { announceFleetChanged } from "./setupEvents";
import type { OllamaUpdateJob } from "@/wire/setup";
import { anyJobActive } from "./ollamaUpdatePresentation";
import { readJobs } from "./ollamaVersionsReader";

/**
 * The update jobs, polled every 1.5 seconds while one runs. When the last running job ends, `onSettled` runs (the
 * versions are read again, so a row shows the version the machine really reports) and the fleet is announced as changed.
 */
export function useOllamaJobs(onSettled: () => Promise<void>) {
  const [jobs, setJobs] = useState<OllamaUpdateJob[]>([]);
  const wasActive = useRef(false);

  const loadJobs = useCallback(async () => {
    try {
      const res = await getJson<unknown>("/api/setup/ollama-updates");
      if (res.ok) setJobs(readJobs(res.data));
    } catch {
      // The backend is restarting; the next tick tries again.
    }
  }, []);

  const active = anyJobActive(jobs);
  usePolling(() => void loadJobs(), 1500, { enabled: active, immediate: false });

  useEffect(() => {
    if (wasActive.current && !active) {
      void onSettled();
      announceFleetChanged();
    }
    wasActive.current = active;
  }, [active, onSettled]);

  return { jobs, loadJobs, active };
}
