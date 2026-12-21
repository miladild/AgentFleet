import assert from "node:assert/strict";
import { test } from "node:test";
import { JSDOM } from "jsdom";
import { fakeIntervals } from "./testTimers.mjs";
import { registerTsResolver } from "./tsResolver.mjs";

// usePolling.ts imports ./pollingLoop without an extension.
registerTsResolver();

// pretendToBeVisual makes the document visible, as a tab in front is; without it jsdom reports a hidden document.
const dom = new JSDOM("<!doctype html><html><body></body></html>", { pretendToBeVisual: true });
globalThis.window = dom.window;
globalThis.document = dom.window.document;
globalThis.IS_REACT_ACT_ENVIRONMENT = true;

const React = await import("react");
const { createRoot } = await import("react-dom/client");
const { usePolling } = await import("./usePolling.ts");
const { act } = React;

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

test("a hidden tab stops the timer, showing it runs the task at once, and opting out keeps polling", async () => {
  const clock = fakeIntervals();
  const root = createRoot(document.createElement("div"));
  let hidden = false;
  // An own property over jsdom's getter, removed again at the end.
  Object.defineProperty(document, "hidden", { configurable: true, get: () => hidden });
  const setHidden = (value) => {
    hidden = value;
    document.dispatchEvent(new dom.window.Event("visibilitychange"));
  };
  try {
    const calls = [];
    await act(() => root.render(React.createElement(Probe, { task: () => calls.push("run"), enabled: true, restartKey: "a" })));
    assert.equal(calls.length, 1);
    assert.equal(clock.timers.size, 1);
    setHidden(true);
    assert.equal(clock.timers.size, 0);
    setHidden(false);
    assert.equal(calls.length, 2);
    assert.equal(clock.timers.size, 1);
    await act(() => root.unmount());

    const always = createRoot(document.createElement("div"));
    const kept = [];
    function Always() {
      usePolling(() => kept.push("run"), 5000, { pauseWhenHidden: false });
      return null;
    }
    await act(() => always.render(React.createElement(Always)));
    setHidden(true);
    assert.equal(clock.timers.size, 1, "a poll that opted out keeps its timer in a hidden tab");
    clock.fire();
    assert.equal(kept.length, 2);
    await act(() => always.unmount());
  } finally {
    delete document.hidden;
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
