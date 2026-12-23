import type { EngineAction, EngineInfo, EngineJob, EngineMachine } from "@/wire/engines";
import { CopyCommand } from "../setup/CopyCommand";
import { OLLAMA_BUTTON } from "../setup/ollamaStyles";
import { EngineJobProgress } from "./EngineJobProgress";
import { availableActions, fitLine, stateLine } from "./enginesPresentation";

const FIT_CLASS = { fits: "text-neutral-500", warning: "text-amber-300", blocked: "text-red-300", unknown: "text-neutral-500" };

/** One engine on one machine: its version, whether the hardware fits, its buttons, its last job and the manual steps. */
export function EngineRow({
  machine,
  engine,
  job,
  viewedRemotely,
  sending,
  onStart,
  onCancel,
}: {
  machine: EngineMachine;
  engine: EngineInfo;
  job: EngineJob | undefined;
  viewedRemotely: boolean;
  sending: boolean;
  onStart: (action: EngineAction) => void;
  onCancel: (job: EngineJob) => void;
}) {
  const actions = availableActions(machine, engine);
  const showSteps = engine.manualSteps.length > 0 && (actions.length === 0 || job?.state === "failed");
  return (
    <div className="py-2 space-y-1">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
        <span className="text-xs text-neutral-100">{engine.label}</span>
        <span className="text-[11px] flex-1 min-w-32 text-neutral-300">{stateLine(engine)}</span>
        {actions.map((action) => (
          <button
            key={action}
            type="button"
            onClick={() => onStart(action)}
            disabled={viewedRemotely || sending || job?.state === "running"}
            title={viewedRemotely ? "Only possible on the computer that runs the fleet" : undefined}
            aria-label={`${action === "install" ? "Install" : "Uninstall"} ${engine.label} on ${machine.name}`}
            className={OLLAMA_BUTTON}
          >
            {action === "install" ? "Install" : "Uninstall"}
          </button>
        ))}
      </div>
      <p className={`text-[11px] ${FIT_CLASS[engine.fit]}`}>{fitLine(engine)}</p>
      {job && <EngineJobProgress job={job} onCancel={viewedRemotely ? undefined : () => onCancel(job)} />}
      {showSteps && (
        <details className="text-[11px] text-neutral-400">
          <summary className="cursor-pointer text-sky-400 hover:underline">Do it by hand</summary>
          <div className="space-y-1 pt-1.5">
            {engine.manualSteps.map((step, index) => (
              <CopyCommand key={index} command={step} />
            ))}
          </div>
        </details>
      )}
    </div>
  );
}
