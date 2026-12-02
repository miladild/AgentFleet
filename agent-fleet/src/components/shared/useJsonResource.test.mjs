import assert from "node:assert/strict";
import { register } from "node:module";
import { test } from "node:test";
import { JSDOM } from "jsdom";

// The hook imports ./apiClient without an extension, which Node does not resolve for .ts files. This resolver adds it.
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
const { useJsonResource } = await import("./useJsonResource.ts");
const { act } = React;

const realFetch = globalThis.fetch;

/** Answers each fetch in turn with the next entry, and records the paths asked for. */
function stubFetch(answers) {
  const calls = [];
  globalThis.fetch = async (path) => {
    calls.push(path);
    const { status = 200, body } = answers.shift();
    return new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } });
  };
  return calls;
}

function Probe({ path, opts, onRender }) {
  onRender(useJsonResource(path, opts));
  return null;
}

/** Mounts the probe and returns the latest hook result. The root is unmounted when the test ends. */
async function mount(t, path, opts) {
  const renders = [];
  const root = createRoot(document.createElement("div"));
  t.after(() => act(() => root.unmount()));
  await act(async () => {
    root.render(React.createElement(Probe, { path, opts, onRender: (result) => renders.push(result) }));
  });
  return { latest: () => renders.at(-1), run: (fn) => act(async () => fn(renders.at(-1))) };
}

test("reads on mount and keeps the body, with no error and loading cleared", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  const calls = stubFetch([{ body: { version: "1" } }]);
  const probe = await mount(t, "/api/x", { failure: "failed", loadOnMount: true });
  assert.deepEqual(calls, ["/api/x"]);
  assert.deepEqual(probe.latest().data, { version: "1" });
  assert.equal(probe.latest().error, null);
  assert.equal(probe.latest().loading, false);
});

test("a failed answer sets the failure message and leaves the data empty", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  stubFetch([{ status: 500, body: {} }]);
  const probe = await mount(t, "/api/x", { failure: "Could not read it.", loadOnMount: true });
  assert.equal(probe.latest().data, null);
  assert.equal(probe.latest().error, "Could not read it.");
});

test("read maps the body to the kept value", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  stubFetch([{ body: { items: [1, 2] } }]);
  const probe = await mount(t, "/api/x", {
    read: (raw) => raw.items,
    failure: "failed",
    loadOnMount: true,
  });
  assert.deepEqual(probe.latest().data, [1, 2]);
});

test("read returning null counts as a failure", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  stubFetch([{ body: { other: true } }]);
  const probe = await mount(t, "/api/x", {
    read: (raw) => (raw && "items" in raw ? raw.items : null),
    failure: "failed",
    loadOnMount: true,
  });
  assert.equal(probe.latest().data, null);
  assert.equal(probe.latest().error, "failed");
});

test("a null path reads nothing", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  const calls = stubFetch([]);
  const probe = await mount(t, null, { failure: "failed", loadOnMount: true });
  assert.deepEqual(calls, []);
  assert.equal(probe.latest().data, null);
  assert.equal(probe.latest().error, null);
});

test("without loadOnMount nothing is read until load is called", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  const calls = stubFetch([{ body: { n: 1 } }]);
  const probe = await mount(t, "/api/x", { failure: "failed" });
  assert.deepEqual(calls, []);
  await probe.run((result) => result.load());
  assert.deepEqual(calls, ["/api/x"]);
  assert.deepEqual(probe.latest().data, { n: 1 });
});

test("a failed reload keeps the last value and sets the failure message", async (t) => {
  t.after(() => (globalThis.fetch = realFetch));
  stubFetch([{ body: { n: 1 } }, { status: 503, body: {} }]);
  const probe = await mount(t, "/api/x", { failure: "failed", loadOnMount: true });
  await probe.run((result) => result.load());
  assert.deepEqual(probe.latest().data, { n: 1 });
  assert.equal(probe.latest().error, "failed");
});
