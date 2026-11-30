import assert from "node:assert/strict";
import { register } from "node:module";
import { test } from "node:test";
import { JSDOM } from "jsdom";

// usePolling.ts imports ./pollingLoop without an extension, which Node does not resolve for .ts files. This resolver adds it.
const resolverSource = `
export async function resolve(specifier, context, nextResolve) {
  try {
    return await nextResolve(specifier, context);
  } catch (error) {
    if (error.code === "ERR_MODULE_NOT_FOUND" && specifier.startsWith("./") && !specifier.endsWith(".ts")) {
      return nextResolve(specifier + ".ts", context);
    }
    throw error;
  }
}`;
register(`data:text/javascript,${encodeURIComponent(resolverSource)}`, import.meta.url);

const dom = new JSDOM("<!doctype html><html><body></body></html>");
globalThis.window = dom.window;
globalThis.document = dom.window.document;
globalThis.IS_REACT_ACT_ENVIRONMENT = true;

const React = await import("react");
const { createRoot } = await import("react-dom/client");
const { usePolling } = await import("./usePolling.ts");
const { act } = React;

/** Replaces the interval timers for one test, so the test fires each tick by hand. */
function fakeIntervals() {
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

function Probe({ task, enabled, restartKey }) {
  usePolling(task, 5000, { enabled, restartKey });
  return null;
}

test("changing only the task keeps the timer and the next tick runs the new task", async () => {
  const clock = fakeIntervals();
  const root = createRoot(document.createElement("div"));
  try {
    const calls = [];
    const first = (isCurrent) => calls.push(["first", isCurrent]);
    const second = (isCurrent) => calls.push(["second", isCurrent]);
    await act(() => root.render(React.createElement(Probe, { task: first, enabled: true, restartKey: "a" })));
    assert.equal(clock.timers.size, 1);
    const [timerId] = clock.timers.keys();

    await act(() => root.render(React.createElement(Probe, { task: second, enabled: true, restartKey: "a" })));
    assert.deepEqual([...clock.timers.keys()], [timerId]);

    clock.fire();
    assert.deepEqual(calls.map(([name]) => name), ["first", "second"]);
  } finally {
    await act(() => root.unmount());
    clock.restore();
  }
});

test("changing the restart key stops the old timer, drops the old run and starts again at once", async () => {
  const clock = fakeIntervals();
  const root = createRoot(document.createElement("div"));
  try {
    const calls = [];
    const task = (name) => (isCurrent) => calls.push([name, isCurrent]);
    await act(() => root.render(React.createElement(Probe, { task: task("thread-1"), enabled: true, restartKey: "thread-1" })));
    const [oldTimer] = clock.timers.keys();
    const [oldRun] = calls.map(([, isCurrent]) => isCurrent);
    assert.equal(calls.length, 1);

    await act(() => root.render(React.createElement(Probe, { task: task("thread-2"), enabled: true, restartKey: "thread-2" })));
    assert.equal(calls.length, 2, "the new key runs the task once at once");
    assert.equal(calls[1][0], "thread-2");
    assert.equal(oldRun(), false, "the earlier run is no longer current");
    assert.equal(clock.timers.size, 1);
    assert.equal(clock.timers.has(oldTimer), false);

    clock.fire();
    assert.equal(calls.at(-1)[0], "thread-2");
  } finally {
    await act(() => root.unmount());
    clock.restore();
  }
});

test("disabling stops the timer without running the task, and unmounting clears it", async () => {
  const clock = fakeIntervals();
  const root = createRoot(document.createElement("div"));
  try {
    const calls = [];
    const task = () => calls.push("run");
    await act(() => root.render(React.createElement(Probe, { task, enabled: true, restartKey: "a" })));
    assert.equal(calls.length, 1);
    await act(() => root.render(React.createElement(Probe, { task, enabled: false, restartKey: "a" })));
    assert.equal(clock.timers.size, 0);
    clock.fire();
    assert.equal(calls.length, 1);
  } finally {
    await act(() => root.unmount());
    clock.restore();
  }
});
