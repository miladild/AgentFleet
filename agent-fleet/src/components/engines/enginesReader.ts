import type { EngineAction, EngineFit, EngineInfo, EngineJob, EngineJobState, EngineMachine, EnginesReport, EngineState } from "@/wire/engines";
import { isRecord, strings } from "../shared/guards.ts";

const STATES: EngineState[] = ["installed", "absent", "unknown"];
const FITS: EngineFit[] = ["fits", "warning", "blocked", "unknown"];
const JOB_STATES: EngineJobState[] = ["running", "done", "failed", "cancelled"];
const ACTIONS: EngineAction[] = ["install", "uninstall"];

/** The engines answer, checked before the panel reads it. An answer without a machines list is refused. */
export function readEngines(raw: unknown): EnginesReport | null {
  if (!isRecord(raw) || !Array.isArray(raw.machines)) return null;
  return { machines: raw.machines.filter(isRecord).map(readMachine) };
}

function readMachine(raw: Record<string, unknown>): EngineMachine {
  return {
    name: text(raw.name) ?? "",
    os: text(raw.os) ?? "",
    installsEnabled: raw.installsEnabled === true,
    engines: Array.isArray(raw.engines) ? raw.engines.filter(isRecord).map(readEngine) : [],
  };
}

function readEngine(raw: Record<string, unknown>): EngineInfo {
  const id = text(raw.id) ?? "";
  return {
    id,
    label: text(raw.label) ?? id,
    state: STATES.find((state) => state === raw.state) ?? "unknown",
    version: text(raw.version),
    fit: FITS.find((fit) => fit === raw.fit) ?? "unknown",
    reason: text(raw.reason),
    canInstall: raw.canInstall === true,
    canUninstall: raw.canUninstall === true,
    manualSteps: strings(raw.manualSteps),
  };
}

/** The jobs answer; a job without an id or with a state or action the panel does not know is left out. */
export function readEngineJobs(raw: unknown): EngineJob[] {
  if (!isRecord(raw) || !Array.isArray(raw.jobs)) return [];
  return raw.jobs.filter(isRecord).flatMap((job) => {
    const id = text(job.id);
    const state = JOB_STATES.find((known) => known === job.state);
    const action = ACTIONS.find((known) => known === job.action);
    if (id === null || state === undefined || action === undefined) return [];
    return [
      {
        id,
        machine: text(job.machine) ?? "",
        engine: text(job.engine) ?? "",
        action,
        state,
        stage: text(job.stage) ?? "",
        doneBytes: number(job.doneBytes),
        totalBytes: number(job.totalBytes),
        message: text(job.message),
      },
    ];
  });
}

function text(value: unknown): string | null {
  return typeof value === "string" && value !== "" ? value : null;
}

function number(value: unknown): number | null {
  return typeof value === "number" ? value : null;
}
