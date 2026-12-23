"use client";

import { EngineRow } from "./EngineRow";
import { jobFor } from "./enginesPresentation";
import { useEngines } from "./useEngines";

/**
 * The inference engines of each machine, with a way to install or uninstall them from here. Nothing is installed or
 * removed until a button is pressed and confirmed, and only from the computer that runs the fleet.
 */
export function EnginesPanel({ viewedRemotely }: { viewedRemotely: boolean }) {
  const { report, jobs, error, loading, sending, load, start, cancel } = useEngines();

  return (
    <section aria-label="Inference engines" className="bg-neutral-800/50 border border-neutral-800 rounded-md p-3 space-y-3">
      <div className="flex items-center gap-2">
        <h3 className="text-xs uppercase tracking-wide text-neutral-500 flex-1">Inference engines</h3>
        <button type="button" onClick={() => void load()} disabled={loading} className="text-xs text-neutral-400 hover:text-neutral-200 disabled:opacity-50">
          {loading ? "Reading..." : "Refresh"}
        </button>
      </div>

      {viewedRemotely && (
        <p className="text-[11px] text-amber-300">
          You opened this page from another computer. Engines can only be installed or uninstalled on the computer that runs the fleet, with this page
          opened on localhost.
        </p>
      )}
      {error && (
        <p role="alert" className="text-[11px] text-red-300">
          {error}
        </p>
      )}

      {report?.machines.map((machine) => (
        <div key={machine.name}>
          <p className="text-xs text-neutral-100">
            <span className="font-mono">{machine.name}</span> <span className="text-[11px] text-neutral-500">{machine.os}</span>
          </p>
          {!machine.installsEnabled && (
            <p className="text-[11px] text-neutral-500">Installing from here is turned off for this machine. The steps to do it by hand are below.</p>
          )}
          <div className="divide-y divide-neutral-800">
            {machine.engines.map((engine) => (
              <EngineRow
                key={engine.id}
                machine={machine}
                engine={engine}
                job={jobFor(jobs, machine.name, engine.id)}
                viewedRemotely={viewedRemotely}
                sending={sending}
                onStart={(action) => void start(machine, engine, action)}
                onCancel={(job) => void cancel(job)}
              />
            ))}
          </div>
        </div>
      ))}
      {report && report.machines.length === 0 && <p className="text-[11px] text-neutral-500">No machine is configured.</p>}
    </section>
  );
}
