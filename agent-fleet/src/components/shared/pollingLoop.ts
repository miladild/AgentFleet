/** The work done on each tick. `isCurrent` turns false once the loop has been stopped, so a late answer can be dropped. */
export type PollTask = (isCurrent: () => boolean) => unknown;

type IntervalHandle = ReturnType<typeof setInterval>;

export type PollTimers = {
  setInterval: (handler: () => void, ms: number) => IntervalHandle;
  clearInterval: (timer: IntervalHandle) => void;
};

/**
 * Runs `task` every `intervalMs` until the returned stop function is called. With `immediate`, the first run
 * happens at once, before the timer starts. Each tick starts the task without waiting for an earlier run to
 * finish, as the existing polls did.
 */
export function startPolling(
  task: PollTask,
  intervalMs: number,
  immediate: boolean,
  timers: PollTimers = { setInterval: (handler, ms) => setInterval(handler, ms), clearInterval: (timer) => clearInterval(timer) },
): () => void {
  let current = true;
  const run = () => {
    void task(() => current);
  };
  if (immediate) run();
  const timer = timers.setInterval(run, intervalMs);
  return () => {
    current = false;
    timers.clearInterval(timer);
  };
}
