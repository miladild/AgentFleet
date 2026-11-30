import assert from "node:assert/strict";
import { test } from "node:test";
import { startPolling } from "./pollingLoop.ts";

/** Fake timers: the test fires the interval by hand, so no real time passes. */
function fakeTimers() {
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

test("an immediate poll runs once at start and then on each tick", () => {
  const clock = fakeTimers();
  let runs = 0;
  startPolling(() => runs++, 3000, true, clock);
  assert.equal(runs, 1);
  const [entry] = clock.timers.values();
  assert.equal(entry.ms, 3000);
  clock.fire();
  clock.fire();
  assert.equal(runs, 3);
});

test("without immediate, nothing runs until the first interval", () => {
  const clock = fakeTimers();
  let runs = 0;
  startPolling(() => runs++, 1500, false, clock);
  assert.equal(runs, 0);
  clock.fire();
  assert.equal(runs, 1);
});

test("stopping clears the timer and marks the running task as no longer current", () => {
  const clock = fakeTimers();
  const seen = [];
  const stop = startPolling((isCurrent) => seen.push(isCurrent), 4000, false, clock);
  clock.fire();
  const [first] = seen;
  assert.equal(first(), true);
  stop();
  assert.equal(clock.timers.size, 0);
  assert.equal(first(), false);
});
