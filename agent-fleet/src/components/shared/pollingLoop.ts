/** The work done on each tick. `isCurrent` turns false once the loop has been stopped, so a late answer can be dropped. */
export type PollTask = (isCurrent: () => boolean) => unknown;

type IntervalHandle = ReturnType<typeof setInterval>;

type PollTimers = {
  setInterval: (handler: () => void, ms: number) => IntervalHandle;
  clearInterval: (timer: IntervalHandle) => void;
};

/**
 * Runs `task` every `intervalMs` until the returned stop function is called. With `immediate`, the first run
 * happens at once, before the timer starts. Each tick starts the task without waiting for an earlier run to
 * finish, as the existing polls did.
 *
 * Given a `doc`, the timer stops while that document is hidden (a background tab asks the server for nothing), and
 * when it is shown again the task runs at once and the timer starts over, so what is drawn is fresh again. A loop
 * started in a hidden tab waits until the tab is shown.
 */
export function startPolling(
  task: PollTask,
  intervalMs: number,
  immediate: boolean,
  timers: PollTimers = { setInterval: (handler, ms) => setInterval(handler, ms), clearInterval: (timer) => clearInterval(timer) },
  doc?: VisibilityTarget,
): () => void {
  let current = true;
  let timer: IntervalHandle | undefined;
  const run = () => {
    void task(() => current);
  };
  const startTimer = () => {
    if (timer === undefined) timer = timers.setInterval(run, intervalMs);
  };
  const stopTimer = () => {
    if (timer === undefined) return;
    timers.clearInterval(timer);
    timer = undefined;
  };
  const onVisibility = () => {
    if (doc?.hidden) {
      stopTimer();
    } else if (timer === undefined) {
      run();
      startTimer();
    }
  };

  if (!doc?.hidden) {
    if (immediate) run();
    startTimer();
  }
  doc?.addEventListener("visibilitychange", onVisibility);
  return () => {
    current = false;
    stopTimer();
    doc?.removeEventListener("visibilitychange", onVisibility);
  };
}

type ChainTimer = ReturnType<typeof setTimeout>;

/** The timer functions a chained loop uses. Tests pass fake ones. */
export type ChainTimers = {
  setTimeout: (handler: () => void, ms: number) => ChainTimer;
  clearTimeout: (timer: ChainTimer | undefined) => void;
};

/** The parts of `document` a chained loop reads: whether the tab is hidden, and its visibility events. */
export type VisibilityTarget = Pick<Document, "hidden" | "addEventListener" | "removeEventListener">;

export type ChainedPollingOptions = {
  /** Stops the timer while the tab is hidden, and reads again as soon as it is shown. */
  pauseWhenHidden: boolean;
  /** Skips a tick while an earlier one is still running. Defaults to true; false lets ticks overlap. */
  guardInFlight?: boolean;
  /** The document to watch. Defaults to the global `document`, and is only read when `pauseWhenHidden` is set. */
  doc?: VisibilityTarget;
  timers?: ChainTimers;
  /**
   * An event that asks for a read at once, without waiting for the pending delay (for instance after the person acted
   * on what is polled). It follows the same rules as any other run: nothing while hidden, nothing over a tick in flight.
   */
  wakeOn?: { target: Pick<EventTarget, "addEventListener" | "removeEventListener">; type: string };
};

/**
 * Runs `tick` once at once, then again after the delay it returns, until the returned stop function is called. A tick
 * that returns nothing ends the loop for good: a finished plan is not read again each time the tab is shown. Each tick reports whether the loop is still running through `isCurrent`, so a
 * late answer can be dropped. Ticks should handle their own errors: an error that escapes one ends the loop's
 * scheduling for that run.
 */
export function startChainedPolling(
  tick: (isCurrent: () => boolean) => Promise<number | void>,
  opts: ChainedPollingOptions,
): () => void {
  const timers: ChainTimers = opts.timers ?? {
    setTimeout: (handler, ms) => setTimeout(handler, ms),
    clearTimeout: (timer) => clearTimeout(timer),
  };
  const doc = opts.pauseWhenHidden ? (opts.doc ?? document) : undefined;
  const guardInFlight = opts.guardInFlight ?? true;
  let stopped = false;
  // Set once a tick has returned nothing: the loop is over, and showing the tab does not start it again. A wake event
  // does, since it says something was done that can change what the loop reads (a finished plan run again).
  let ended = false;
  let inFlight = false;
  let timer: ChainTimer | undefined;

  const isHidden = () => doc?.hidden === true;

  // Keeps one timer at most: each finished tick replaces whatever timer was pending.
  const schedule = (delayMs: number | void) => {
    timers.clearTimeout(timer);
    timer = undefined;
    if (!stopped && delayMs !== undefined && !isHidden()) timer = timers.setTimeout(run, delayMs);
  };

  const run = async (): Promise<void> => {
    timers.clearTimeout(timer);
    timer = undefined;
    if (stopped || ended || isHidden() || (guardInFlight && inFlight)) return;
    inFlight = true;
    let next: number | void = undefined;
    try {
      next = await tick(() => !stopped);
      if (next === undefined) ended = true;
    } finally {
      inFlight = false;
      schedule(next);
    }
  };

  const onVisibility = () => {
    if (isHidden()) timers.clearTimeout(timer);
    else void run();
  };
  const onWake = () => {
    ended = false;
    void run();
  };
  doc?.addEventListener("visibilitychange", onVisibility);
  opts.wakeOn?.target.addEventListener(opts.wakeOn.type, onWake);
  void run();

  return () => {
    stopped = true;
    timers.clearTimeout(timer);
    doc?.removeEventListener("visibilitychange", onVisibility);
    opts.wakeOn?.target.removeEventListener(opts.wakeOn.type, onWake);
  };
}
