/** Bytes in one kibibyte, for the size labels that divide by powers of 1024. */
export const BYTES_PER_KIB = 1024;

/** Bytes in one mebibyte. */
export const BYTES_PER_MIB = BYTES_PER_KIB * BYTES_PER_KIB;

/** Bytes in one gibibyte. */
export const BYTES_PER_GIB = BYTES_PER_MIB * BYTES_PER_KIB;

/**
 * Turns a plan status such as "in-progress" into words. Only the first hyphen is replaced, which is
 * how the plan status labels have always read; use `kindWords` for event kinds, which replace every hyphen.
 */
export function statusWords(status: string): string {
  return status.replace("-", " ");
}

/** Turns an event kind such as "step-started" into words, replacing every hyphen. */
export function kindWords(kind: string): string {
  return kind.replace(/-/g, " ");
}

/** The time of an ISO timestamp in the browser's locale, for a log line. */
export function formatTime(iso: string): string {
  return new Date(iso).toLocaleTimeString();
}

/** The date and time of an ISO timestamp in the browser's locale. */
export function formatDateTime(iso: string): string {
  return new Date(iso).toLocaleString();
}

/** The "N of M steps" line that sits under a plan's name, followed by when the plan last changed. */
export function planProgressText(plan: { stepsDone: number; stepsTotal: number; updatedUtc: string }): string {
  return `${plan.stepsDone} of ${plan.stepsTotal} steps - ${formatDateTime(plan.updatedUtc)}`;
}
