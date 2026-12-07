import type { ModelPull } from "@/wire/setup";

const GIGABYTE = 1024 ** 3;

/** A byte count in gigabytes: whole numbers above 10 GB, one decimal below. */
export function formatGb(bytes: number): string {
  return (bytes / 1024 / 1024 / 1024).toFixed(bytes > 10 * GIGABYTE ? 0 : 1);
}

/** The share of a download that is done, as a whole percentage; zero while the total is unknown. */
export function pullPercent(pull: Pick<ModelPull, "completed" | "total">): number {
  return pull.total > 0 ? Math.floor((pull.completed / pull.total) * 100) : 0;
}

/** The newest download of a model on a machine, when several were started. */
export function findPull(pulls: ModelPull[], model: string, matchesMachine: (url: string) => boolean): ModelPull | undefined {
  return [...pulls].reverse().find((p) => p.model === model && matchesMachine(p.url));
}
