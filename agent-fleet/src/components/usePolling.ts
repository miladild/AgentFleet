import { useEffect, useRef } from "react";
import { startPolling, type PollTask } from "./pollingLoop";

export type PollingOptions = {
  /** False stops the timer (and does not run the task). Defaults to true. */
  enabled?: boolean;
  /** Whether the first run happens at once, not after the first interval. Defaults to true. */
  immediate?: boolean;
};

/**
 * Calls `task` every `intervalMs` while `enabled`, and stops when disabled or unmounted. The task is read through a
 * ref, so a new function on each render does not restart the timer; the timer restarts only when `enabled`,
 * `immediate` or `intervalMs` change. Data and error state stay with the caller.
 */
export function usePolling(task: PollTask, intervalMs: number, { enabled = true, immediate = true }: PollingOptions = {}): void {
  const taskRef = useRef(task);
  useEffect(() => {
    taskRef.current = task;
  });

  useEffect(() => {
    if (!enabled) return;
    return startPolling((isCurrent) => taskRef.current(isCurrent), intervalMs, immediate);
  }, [enabled, immediate, intervalMs]);
}
