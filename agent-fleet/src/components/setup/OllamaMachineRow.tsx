import { ManualSteps } from "./OllamaManualSteps";
import type { OllamaLatest, OllamaMachine, OllamaUpdateJob } from "@/wire/setup";
import { addressLabel, jobLine, versionLine } from "./ollamaUpdatePresentation";
import { OLLAMA_BUTTON } from "./ollamaStyles";

function jobClass(job: OllamaUpdateJob): string {
  if (job.state === "failed") return "text-red-300";
  if (job.state === "done") return "text-emerald-400";
  return "text-sky-300";
}

const SHOWN_JOB_STATES = ["queued", "running", "failed", "done"];

/** One machine: its nodes, address and version, its Update button, the last update job, and manual steps. */
export function OllamaMachineRow({
  machine,
  latest,
  job,
  starting,
  onUpdate,
}: {
  machine: OllamaMachine;
  latest: OllamaLatest | null;
  job: OllamaUpdateJob | undefined;
  starting: boolean;
  onUpdate: () => void;
}) {
  return (
    <div className="py-2 space-y-1">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
        <span className="font-mono text-xs text-neutral-100">{machine.nodes.join(", ")}</span>
        <span className="font-mono text-[11px] text-neutral-500">{addressLabel(machine.url)}</span>
        <span className={`text-[11px] flex-1 min-w-32 ${machine.answers ? "text-neutral-300" : "text-amber-300"}`}>
          {versionLine(machine, latest)}
        </span>
        <button
          type="button"
          onClick={onUpdate}
          disabled={starting || !machine.canUpdate}
          title={machine.blockedReason ?? `Update to ${latest?.version ?? "the newest release"}`}
          className={OLLAMA_BUTTON}
        >
          Update
        </button>
      </div>
      {!machine.canUpdate && !machine.upToDate && latest && machine.blockedReason && (
        <p className="text-[11px] text-neutral-500">{machine.blockedReason}</p>
      )}
      {job && SHOWN_JOB_STATES.includes(job.state) && <p className={`text-[11px] ${jobClass(job)}`}>{jobLine(job)}</p>}
      <ManualSteps machine={machine} />
    </div>
  );
}
