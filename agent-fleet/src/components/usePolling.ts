import { useEffect, useRef } from "react";
import { startPolling, type PollTask } from "./pollingLoop";

export type PollingOptions = {
  /** False stops the timer (and does not run the task). Defaults to true. */
  enabled?: boolean;
  /** Whether the first run happens at once, not after the first interval. Defaults to true. */
  immediate?: boolean;
  /**
   * A value for the thing being polled (for example the open thread or job). When it changes, the timer restarts and,
   * with `immediate`, the task runs at once. Defaults to none, so the timer is not restarted by it.
   */
  restartKey?: string | null;
};

/**
 * Calls `task` every `intervalMs` while `enabled`, and stops when disabled or unmounted. The task is read through a
 * ref, so a new function on each render does not restart the timer; the timer restarts only when `enabled`,
 * `immediate`, `intervalMs` or `restartKey` change. Data and error state stay with the caller.
 */
export function usePolling(task: PollTask, intervalMs: number, { enabled = true, immediate = true, restartKey = null }: PollingOptions = {}): void {
  const taskRef = useRef(task);
  useEffect(() => {
    taskRef.current = task;
  });

  useEffect(() => {
    if (!enabled) return;
    return startPolling((isCurrent) => taskRef.current(isCurrent), intervalMs, immediate);
  }, [enabled, immediate, intervalMs, restartKey]);
}
