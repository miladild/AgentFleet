/**
 * The milliseconds the top-bar timer shows: from the start to the end, or to now while it still runs. now is the browser
 * clock; offset is how far the server's clock is ahead of it, so that a start and end stamped by the server are measured
 * on the server's clock. Never negative; null when there is no start yet.
 */
export function elapsedMs(from: number | null, until: number | null, now: number, offset = 0): number | null {
  if (from === null) return null;
  return Math.max(0, (until ?? now + offset) - from);
}

/**
 * How long to wait before the next clock tick: every second while the elapsed timer runs, else only at the next minute
 * boundary, which is when the hours-and-minutes wall clock next changes.
 */
export function nextTickMs(running: boolean, now: number): number {
  if (running) return 1000;
  return 60_000 - (now % 60_000) + 20;
}
