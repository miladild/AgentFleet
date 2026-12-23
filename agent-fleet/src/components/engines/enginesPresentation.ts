import type { EngineAction, EngineInfo, EngineJob, EngineMachine } from "@/wire/engines";

/** Whether the engine is on the machine, and its version when known. */
export function stateLine(engine: EngineInfo): string {
  if (engine.state === "absent") return "Not installed";
  if (engine.state === "unknown") return "Could not tell whether it is installed";
  return engine.version ? `Installed, version ${engine.version}` : "Installed, version unknown";
}

const FIT_TEXT = {
  fits: "Fits this machine's hardware",
  warning: "May not run well on this machine",
  blocked: "Does not fit this machine",
  unknown: "Hardware fit unknown",
};

/** Whether the machine's hardware can run the engine, with the reason when there is one. */
export function fitLine(engine: EngineInfo): string {
  return engine.reason ? `${FIT_TEXT[engine.fit]}: ${engine.reason}` : FIT_TEXT[engine.fit];
}

/** The actions the fleet can do for an engine on a machine. None when installs are off there. */
export function availableActions(machine: EngineMachine, engine: EngineInfo): EngineAction[] {
  if (!machine.installsEnabled) return [];
  const actions: EngineAction[] = [];
  if (engine.canInstall) actions.push("install");
  if (engine.canUninstall) actions.push("uninstall");
  return actions;
}

/** The question asked before anything is installed or removed. */
export function confirmQuestion(machine: EngineMachine, engine: EngineInfo, action: EngineAction): string {
  if (action === "uninstall") {
    return `Uninstall ${engine.label} from machine "${machine.name}"?\n\nThis removes third-party software from that machine.`;
  }
  const warning = engine.fit === "fits" ? "" : `\n\n${fitLine(engine)}`;
  return `Install ${engine.label} on machine "${machine.name}"?\n\nThis installs third-party software on that machine.${warning}`;
}

/** The job to show for an engine on a machine: the running one, or else the last in the list. */
export function jobFor(jobs: EngineJob[], machine: string, engine: string): EngineJob | undefined {
  const own = jobs.filter((job) => job.machine === machine && job.engine === engine);
  return own.find((job) => job.state === "running") ?? own.at(-1);
}

/** What a job is doing or how it ended. */
export function jobLine(job: EngineJob): string {
  const action = job.action === "install" ? "Install" : "Uninstall";
  if (job.state === "running") {
    const parts = [job.stage || (job.action === "install" ? "Installing" : "Uninstalling"), sizeText(job)];
    return parts.filter((part) => part !== null).join(" · ");
  }
  const ending = { done: "finished", failed: "failed", cancelled: "cancelled" }[job.state];
  return job.message ? `${action} ${ending}: ${job.message}` : `${action} ${ending}.`;
}

/** The share of a job's download that is done, as a whole percentage; null while the total is unknown. */
export function jobPercent(job: EngineJob): number | null {
  if (job.doneBytes === null || !job.totalBytes) return null;
  return Math.min(100, Math.floor((job.doneBytes / job.totalBytes) * 100));
}

function sizeText(job: EngineJob): string | null {
  if (job.doneBytes === null) return null;
  return job.totalBytes ? `${megabytes(job.doneBytes)} of ${megabytes(job.totalBytes)} MB` : `${megabytes(job.doneBytes)} MB`;
}

function megabytes(bytes: number): string {
  return (bytes / 1024 / 1024).toFixed(0);
}
