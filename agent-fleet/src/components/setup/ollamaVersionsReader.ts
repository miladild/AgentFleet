import type { OllamaLatest, OllamaMachine, OllamaUpdateJob, OllamaVersionsReport } from "./ollamaUpdatePresentation";
import { isRecord, strings } from "../shared/guards.ts";

/** The machines answer, checked before the panel reads it. An answer without a machines list is refused; a machine
 * or step with a missing or wrong-typed list gets an empty one, so its row still shows. */
export function readReport(raw: unknown): OllamaVersionsReport | null {
  if (!isRecord(raw) || !Array.isArray(raw.machines)) return null;
  const machines = raw.machines.filter(isRecord).map((machine) => ({
    ...machine,
    url: typeof machine.url === "string" ? machine.url : "",
    nodes: strings(machine.nodes),
    manualSteps: Array.isArray(machine.manualSteps)
      ? machine.manualSteps.filter(isRecord).map((step) => ({ ...step, commands: strings(step.commands) }))
      : [],
  }));
  return {
    machines: machines as OllamaMachine[],
    latest: isRecord(raw.latest) ? (raw.latest as OllamaLatest) : null,
    planRunning: raw.planRunning === true,
    updateRunning: raw.updateRunning === true,
  };
}

/** The update jobs answer; anything that is not a list of jobs is treated as no jobs. */
export function readJobs(raw: unknown): OllamaUpdateJob[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .filter(isRecord)
    .filter((job) => typeof job.url === "string" && typeof job.state === "string")
    .map((job) => ({ ...job, nodes: strings(job.nodes), status: typeof job.status === "string" ? job.status : "" })) as OllamaUpdateJob[];
}
