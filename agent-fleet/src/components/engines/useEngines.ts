import { useCallback, useEffect, useRef, useState } from "react";
import type { EngineAction, EngineInfo, EngineJob, EngineMachine, EnginesReport } from "@/wire/engines";
import { announceFleetChanged } from "../setup/setupEvents";
import { getJson } from "../shared/apiClient";
import { useJsonResource } from "../shared/useJsonResource";
import { usePolling } from "../shared/usePolling";
import { confirmQuestion } from "./enginesPresentation";
import { readEngineJobs, readEngines } from "./enginesReader";
import { cancelEngineJob, startEngineJob } from "./enginesRequests";

/**
 * The machines' engines, the install and uninstall jobs, and the ways to start and cancel one. The jobs are polled while
 * the panel is open, faster while one runs; when the last one ends the engines are read again.
 */
export function useEngines() {
  const { data: report, error: loadError, loading, load } = useJsonResource<EnginesReport>("/api/engines", {
    read: readEngines,
    failure: "Could not read the engines from the backend.",
    loadOnMount: true,
  });
  const [jobs, setJobs] = useState<EngineJob[]>([]);
  const [actionError, setActionError] = useState<string | null>(null);
  const [sending, setSending] = useState(false);

  const loadJobs = useCallback(async () => {
    const res = await getJson<unknown>("/api/engines/jobs");
    // On a failed read the last known jobs stay, and the next tick tries again.
    if (res.ok) setJobs(readEngineJobs(res.data));
  }, []);

  const active = jobs.some((job) => job.state === "running");
  usePolling(loadJobs, active ? 1500 : 5000);

  const wasActive = useRef(false);
  useEffect(() => {
    if (wasActive.current && !active) {
      void load();
      announceFleetChanged();
    }
    wasActive.current = active;
  }, [active, load]);

  async function send(request: () => Promise<string | null>) {
    setSending(true);
    setActionError(await request());
    await loadJobs();
    setSending(false);
  }

  async function start(machine: EngineMachine, engine: EngineInfo, action: EngineAction) {
    if (!window.confirm(confirmQuestion(machine, engine, action))) return;
    await send(() => startEngineJob(machine.name, engine.id, action));
    // A job that ended before the first poll saw it running has already changed what is installed.
    await load();
  }

  const cancel = (job: EngineJob) => send(() => cancelEngineJob(job.id));

  return { report, jobs, error: actionError ?? loadError, loading, sending, load, start, cancel };
}
