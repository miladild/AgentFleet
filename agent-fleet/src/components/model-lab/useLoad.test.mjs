import assert from "node:assert/strict";
import { test } from "node:test";
import { JSDOM } from "jsdom";
import { registerTsResolver } from "../shared/tsResolver.mjs";

// useLoad.ts imports types from ./modelLabApi; the resolver keeps the import path the same as the app's.
registerTsResolver();

const dom = new JSDOM("<!doctype html><html><body></body></html>");
globalThis.window = dom.window;
globalThis.document = dom.window.document;
globalThis.IS_REACT_ACT_ENVIRONMENT = true;

const React = await import("react");
const { createRoot } = await import("react-dom/client");
const { useLoad } = await import("./useLoad.ts");
const { act } = React;

/** A read the test answers by hand, so it can check what is on screen while the read is still running. */
function manualReads() {
  const reads = [];
  const read = () => {
    let resolve;
    const promise = new Promise((done) => {
      resolve = done;
    });
    reads.push({ resolve });
    return promise;
  };
  return { reads, read };
}

function Probe({ keyValue, read, keepData, onRender }) {
  const result = useLoad(keyValue, read, { keepData });
  onRender(result);
  return null;
}

/** Mounts the probe and returns what it last rendered, plus the helpers to drive it. */
async function mount(props) {
  const root = createRoot(document.createElement("div"));
  const seen = { latest: null };
  const render = (next) =>
    act(async () => root.render(React.createElement(Probe, { ...props, ...next, onRender: (value) => (seen.latest = value) })));
  await render({});
  return { seen, render, unmount: () => act(() => root.unmount()) };
}

test("a retry without keepData blanks the data while the read runs again", async () => {
  const { reads, read } = manualReads();
  const view = await mount({ keyValue: null, read, keepData: false });
  await act(async () => reads[0].resolve({ ok: true, data: ["first"] }));
  assert.deepEqual(view.seen.latest.load, { status: "ready", data: ["first"] });

  await act(async () => view.seen.latest.retry());
  assert.equal(view.seen.latest.load.status, "loading");
  await view.unmount();
});

test("with keepData a retry keeps the data on screen until the new answer comes", async () => {
  const { reads, read } = manualReads();
  const view = await mount({ keyValue: null, read, keepData: true });
  await act(async () => reads[0].resolve({ ok: true, data: ["first"] }));

  await act(async () => view.seen.latest.retry());
  assert.deepEqual(view.seen.latest.load, { status: "ready", data: ["first"] }, "the old data stays while the refresh runs");

  await act(async () => reads[1].resolve({ ok: true, data: ["second"] }));
  assert.deepEqual(view.seen.latest.load, { status: "ready", data: ["second"] });
  await view.unmount();
});

test("with keepData a failed refresh shows its error in place of the old data", async () => {
  const { reads, read } = manualReads();
  const view = await mount({ keyValue: null, read, keepData: true });
  await act(async () => reads[0].resolve({ ok: true, data: ["first"] }));

  await act(async () => view.seen.latest.retry());
  await act(async () => reads[1].resolve({ ok: false, message: "The backend is down." }));
  assert.deepEqual(view.seen.latest.load, { status: "error", message: "The backend is down." });
  await view.unmount();
});

test("with keepData a change of key still starts from loading, since the data is for another key", async () => {
  const { reads, read } = manualReads();
  const view = await mount({ keyValue: "a", read, keepData: true });
  await act(async () => reads[0].resolve({ ok: true, data: ["for a"] }));

  await view.render({ keyValue: "b" });
  assert.equal(view.seen.latest.load.status, "loading");
  await view.unmount();
});
