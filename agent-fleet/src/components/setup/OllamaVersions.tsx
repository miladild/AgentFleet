"use client";

import { useEffect } from "react";
import { jobFor, latestLine, updateAllBlockedReason, updatableMachines } from "./ollamaUpdatePresentation";
import { OllamaMachineRow } from "./OllamaMachineRow";
import { OllamaVersionsHeader } from "./OllamaVersionsHeader";
import { useOllamaActions } from "./useOllamaActions";
import { useOllamaJobs } from "./useOllamaJobs";
import { useOllamaVersions } from "./useOllamaVersions";

/**
 * Which version of Ollama each machine runs, and a way to update it from here. Nothing contacts GitHub until Check for
 * updates is pressed, and nothing is downloaded or installed until an Update button is pressed and confirmed.
 */
export function OllamaVersions() {
  const { report, error, setError, loading, load } = useOllamaVersions();
  const { jobs, loadJobs } = useOllamaJobs(load);
  const { checking, starting, check, update } = useOllamaActions({ report, setError, load, loadJobs });

  useEffect(() => {
    void load();
    void loadJobs();
  }, [load, loadJobs]);

  const allBlocked = report ? updateAllBlockedReason(report) : "Reading the machines...";

  return (
    <div className="bg-neutral-800/50 border border-neutral-800 rounded-md p-3 space-y-3">
      <OllamaVersionsHeader
        loading={loading}
        checking={checking}
        starting={starting}
        allBlocked={allBlocked}
        onRefresh={() => void load()}
        onCheck={() => void check()}
        onUpdateAll={() => report && void update(updatableMachines(report), true)}
      />

      <p className="text-[11px] text-neutral-500">
        {report ? latestLine(report.latest, new Date()) : "Reading the machines..."} The fleet asks GitHub only when you press Check for updates.
      </p>
      {report?.planRunning && (
        <p className="text-[11px] text-amber-300">A plan is running or approved, so updates are off until it has finished: an update restarts Ollama.</p>
      )}
      {error && <p className="text-[11px] text-red-300">{error}</p>}

      <div className="divide-y divide-neutral-800">
        {report?.machines.map((machine) => (
          <OllamaMachineRow
            key={machine.url}
            machine={machine}
            latest={report.latest}
            job={jobFor(jobs, machine.url)}
            starting={starting}
            onUpdate={() => void update([machine], false)}
          />
        ))}
        {report && report.machines.length === 0 && <p className="py-2 text-[11px] text-neutral-500">No Ollama machine is configured.</p>}
      </div>
    </div>
  );
}
