/**
 * Fake timer helpers for the polling tests. Each returns a clock the test fires by hand, so no real time passes.
 */

/**
 * Fake clock passed into startPolling: the test fires each registered interval by hand.
 * @returns {{ timers: Map<number, { handler: Function, ms: number }>, setInterval: Function, clearInterval: Function, fire: () => void }}
 */
export function fakeTimers() {
  const timers = new Map();
  let next = 1;
  return {
    timers,
    setInterval(handler, ms) {
      const id = next++;
      timers.set(id, { handler, ms });
      return id;
    },
    clearInterval(id) {
      timers.delete(id);
    },
    fire() {
      for (const { handler } of [...timers.values()]) handler();
    },
  };
}

/**
 * Fake one-shot timeouts for the chained polling tests. `fire()` runs every timeout that is pending when it is called,
 * each once; a timeout a run schedules while firing waits for the next `fire()`.
 * @returns {{ timers: Map<number, { handler: Function, ms: number }>, setTimeout: Function, clearTimeout: Function, fire: () => void }}
 */
export function fakeTimeouts() {
  const timers = new Map();
  let next = 1;
  return {
    timers,
    setTimeout(handler, ms) {
      const id = next++;
      timers.set(id, { handler, ms });
      return id;
    },
    clearTimeout(id) {
      timers.delete(id);
    },
    fire() {
      for (const [id, { handler }] of [...timers]) {
        timers.delete(id);
        handler();
      }
    },
  };
}

/**
 * Replaces the global interval timers for one test, so the test fires each tick by hand.
 * Call restore() in a finally block to put the real timers back.
 * @returns {{ timers: Map<number, { handler: Function, ms: number }>, fire: () => void, restore: () => void }}
 */
export function fakeIntervals() {
  const timers = new Map();
  let next = 1;
  const realSet = globalThis.setInterval;
  const realClear = globalThis.clearInterval;
  globalThis.setInterval = (handler, ms) => {
    const id = next++;
    timers.set(id, { handler, ms });
    return id;
  };
  globalThis.clearInterval = (id) => {
    timers.delete(id);
  };
  return {
    timers,
    fire() {
      for (const { handler } of [...timers.values()]) handler();
    },
    restore() {
      globalThis.setInterval = realSet;
      globalThis.clearInterval = realClear;
    },
  };
}
