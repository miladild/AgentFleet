import type { FitLatestResult } from "@/wire/models";
import { formatSetupFitSummary } from "../models/fitPresentation";
import type { SetupReport } from "@/wire/setup";
import { DownloadButton } from "./setupApi";
import { tagged, type NodeLite } from "./setupModel";

/** The part of the Setup tab about this computer: its memory and disk, the model it runs, and the models that suit it. */
export function SetupThisComputer({
  report,
  localNode,
  installed,
  isInstalled,
  measuredFit,
  use,
}: {
  report: SetupReport;
  localNode: NodeLite | undefined;
  installed: string[] | null;
  isInstalled: (model: string) => boolean;
  measuredFit: FitLatestResult | null;
  use: (model: string) => void;
}) {
  const hw = report.hardware;

  return (
    <div className="bg-neutral-800/50 border border-neutral-800 rounded-md p-3 space-y-2">
      <h3 className="text-xs uppercase tracking-wide text-neutral-500">This computer</h3>
      <p className="text-xs text-neutral-300">
        {hw.ramGb.toFixed(0)} GB memory
        {hw.gpu ? ` · ${hw.gpu}${hw.vramGb > 0 ? ` (${hw.vramGb.toFixed(0)} GB)` : ""}` : " · no large graphics card found"}
        {hw.freeDiskGb !== null ? ` · ${hw.freeDiskGb.toFixed(0)} GB free for models` : ""}
      </p>
      {localNode ? (
        <div className="space-y-1.5">
          <p className="text-xs text-neutral-400">
            <span className="font-mono text-neutral-200">{localNode.name}</span> (this computer) uses{" "}
            <span className="font-mono text-neutral-200">{localNode.model}</span>
            {installed === null ? "." : isInstalled(localNode.model) ? ", which is downloaded." : ", which is not downloaded yet."} Models
            that suit this computer:
          </p>
          {report.suggestions.map((s) => {
            const inUse = tagged(s.model) === tagged(localNode.model);
            const fitSummary = formatSetupFitSummary(s.model, measuredFit);
            return (
              <div key={s.model} className="flex flex-wrap items-center gap-x-3 gap-y-1 bg-neutral-900/60 rounded px-2 py-1.5">
                <span className="font-mono text-xs text-neutral-100">{s.model}</span>
                {s.recommended && <span className="text-[10px] uppercase tracking-wide text-sky-300">recommended</span>}
                <span className="text-[11px] text-neutral-500 flex-1 min-w-40">
                  {s.downloadGb ? `${s.downloadGb} GB. ` : ""}
                  {fitSummary?.replacesStaticReason ? fitSummary.line : s.why}
                  {fitSummary && !fitSummary.replacesStaticReason && <span className="block">{fitSummary.line}</span>}
                </span>
                {inUse && isInstalled(s.model) ? (
                  <span className="text-[11px] text-emerald-400">in use</span>
                ) : isInstalled(s.model) ? (
                  <button type="button" onClick={() => void use(s.model)} className="text-xs text-sky-400 hover:underline">
                    Use it
                  </button>
                ) : installed !== null ? (
                  <DownloadButton
                    compact
                    url={localNode.url}
                    model={s.model}
                    label={inUse ? "Download" : "Download and use"}
                    onDone={() => void use(s.model)}
                  />
                ) : null}
              </div>
            );
          })}
          {installed && installed.length > 0 && (
            <p className="text-[11px] text-neutral-500">
              Already downloaded here:{" "}
              {installed.map((m, i) => (
                <span key={m}>
                  {i > 0 && ", "}
                  {tagged(m) === tagged(localNode.model) ? (
                    <span className="font-mono text-neutral-300">{m}</span>
                  ) : (
                    <button type="button" onClick={() => void use(m)} className="font-mono text-sky-400 hover:underline" title="Use this model on this computer">
                      {m}
                    </button>
                  )}
                </span>
              ))}
              . Click one to use it instead.
            </p>
          )}
        </div>
      ) : (
        <p className="text-xs text-neutral-500">None of your machines is this computer, so it only runs the fleet itself.</p>
      )}
    </div>
  );
}
