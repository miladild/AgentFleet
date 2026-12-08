import assert from "node:assert/strict";
import { test } from "node:test";
import { startChainedPolling, startPolling } from "./pollingLoop.ts";
import { fakeTimeouts, fakeTimers } from "./testTimers.mjs";

// Lets the awaited tick and the scheduling after it finish.
const flush = () => new Promise((resolve) => setImmediate(resolve));

// A stand-in for document: a hidden flag and visibilitychange listeners that `show` calls.
function fakeDocument() {
  const listeners = new Set();
  return {
    hidden: false,
    listeners,
    addEventListener(_type, listener) {
      listeners.add(listener);
    },
    removeEventListener(_type, listener) {
      listeners.delete(listener);
    },
    setHidden(hidden) {
      this.hidden = hidden;
      for (const listener of [...listeners]) listener();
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

test("a chained poll runs at once, then after the delay each tick returns", async () => {
  const clock = fakeTimeouts();
  const delays = [1500, 4000];
  let runs = 0;
  startChainedPolling(async () => {
    runs++;
    return delays.shift();
  }, { pauseWhenHidden: false, timers: clock });
  await flush();
  assert.equal(runs, 1);
  assert.equal([...clock.timers.values()][0].ms, 1500);
  clock.fire();
  await flush();
  assert.equal(runs, 2);
  assert.equal([...clock.timers.values()][0].ms, 4000);
});

test("a tick that returns nothing stops the chain", async () => {
  const clock = fakeTimeouts();
  let runs = 0;
  startChainedPolling(async () => {
    runs++;
  }, { pauseWhenHidden: false, timers: clock });
  await flush();
  assert.equal(clock.timers.size, 0);
  clock.fire();
  await flush();
  assert.equal(runs, 1);
});

test("the in-flight guard skips a visibility-triggered run while an earlier tick is still waiting", async () => {
  const doc = fakeDocument();
  const clock = fakeTimeouts();
  let runs = 0;
  startChainedPolling(() => {
    runs++;
    return new Promise(() => {});
  }, { pauseWhenHidden: true, doc, timers: clock });
  doc.setHidden(false);
  assert.equal(runs, 1);
});

test("without the in-flight guard, a visibility-triggered run starts while an earlier tick is still waiting", async () => {
  const doc = fakeDocument();
  const clock = fakeTimeouts();
  let runs = 0;
  startChainedPolling(() => {
    runs++;
    return new Promise(() => {});
  }, { pauseWhenHidden: true, guardInFlight: false, doc, timers: clock });
  doc.setHidden(false);
  assert.equal(runs, 2);
});

test("a hidden tab clears the timer, and showing it again runs at once", async () => {
  const doc = fakeDocument();
  const clock = fakeTimeouts();
  let runs = 0;
  startChainedPolling(async () => {
    runs++;
    return 2000;
  }, { pauseWhenHidden: true, doc, timers: clock });
  await flush();
  assert.equal(runs, 1);
  assert.equal(clock.timers.size, 1);
  doc.setHidden(true);
  assert.equal(clock.timers.size, 0);
  clock.fire();
  await flush();
  assert.equal(runs, 1);
  doc.setHidden(false);
  await flush();
  assert.equal(runs, 2);
});

test("stopping marks the running tick as no longer current, clears the timer and drops the visibility listener", async () => {
  const doc = fakeDocument();
  const clock = fakeTimeouts();
  let current = null;
  const stop = startChainedPolling(async (isCurrent) => {
    current = isCurrent;
    return 1000;
  }, { pauseWhenHidden: true, doc, timers: clock });
  await flush();
  assert.equal(current(), true);
  stop();
  assert.equal(current(), false);
  assert.equal(clock.timers.size, 0);
  assert.equal(doc.listeners.size, 0);
});

test("a wake event reads at once instead of waiting for the pending delay, and stopping drops its listener", async () => {
  const clock = fakeTimeouts();
  const wake = new EventTarget();
  let runs = 0;
  const stop = startChainedPolling(async () => {
    runs++;
    return 15000;
  }, { pauseWhenHidden: false, timers: clock, wakeOn: { target: wake, type: "acted" } });
  await flush();
  assert.equal(runs, 1);
  wake.dispatchEvent(new Event("acted"));
  await flush();
  assert.equal(runs, 2);
  assert.equal(clock.timers.size, 1);
  stop();
  wake.dispatchEvent(new Event("acted"));
  await flush();
  assert.equal(runs, 2);
});
