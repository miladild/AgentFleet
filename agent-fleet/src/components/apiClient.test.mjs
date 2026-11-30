import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { getJson } from "./apiClient.ts";

const realFetch = globalThis.fetch;

afterEach(() => {
  globalThis.fetch = realFetch;
});

/** Replaces fetch for one test and records each call, so a test can check exactly what was sent. */
function stubFetch(answer) {
  const calls = [];
  globalThis.fetch = async (url, init) => {
    calls.push({ url, init });
    return answer(init);
  };
  return calls;
}

test("a GET sends the path with cache no-store and nothing else", async () => {
  const calls = stubFetch(() => Response.json({ a: 1 }));
  await getJson("/api/contexts/abc?limit=8");
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "/api/contexts/abc?limit=8");
  assert.deepEqual(calls[0].init, { cache: "no-store" });
});

test("a successful answer returns the parsed body and the status", async () => {
  stubFetch(() => Response.json({ a: 1 }, { status: 200 }));
  assert.deepEqual(await getJson("/api/x"), { ok: true, data: { a: 1 }, status: 200 });
});

test("a non-ok answer is not ok and keeps its status", async () => {
  stubFetch(() => new Response(JSON.stringify({ reason: "missing" }), { status: 404 }));
  const result = await getJson("/api/x");
  assert.equal(result.ok, false);
  assert.equal(result.status, 404);
});

test("a thrown fetch comes back as not ok with status 0 instead of throwing", async () => {
  stubFetch(() => {
    throw new TypeError("fetch failed");
  });
  const result = await getJson("/api/x");
  assert.equal(result.ok, false);
  assert.equal(result.status, 0);
});

test("a 2xx answer whose body is not JSON is not ok and keeps the real status", async () => {
  stubFetch(() => new Response("<html>not json</html>", { status: 200 }));
  const result = await getJson("/api/x");
  assert.equal(result.ok, false);
  assert.equal(result.status, 200);
});

test("no timeout is applied unless one is asked for", async () => {
  const calls = stubFetch(() => Response.json([]));
  await getJson("/api/slow");
  assert.equal("signal" in calls[0].init, false);
});

test("a timeout asked for aborts a request that never answers", async () => {
  globalThis.fetch = (url, init) =>
    new Promise((_resolve, reject) => {
      init.signal.addEventListener("abort", () => reject(init.signal.reason));
    });
  const result = await getJson("/api/never", { timeoutMs: 20 });
  assert.equal(result.ok, false);
  assert.equal(result.status, 0);
});

test("a caller's signal is passed through unchanged when no timeout is asked for", async () => {
  const controller = new AbortController();
  const calls = stubFetch(() => Response.json({}));
  await getJson("/api/x", { signal: controller.signal });
  assert.equal(calls[0].init.signal, controller.signal);
});

test("a caller's abort stops a request even when a timeout is also set", async () => {
  const controller = new AbortController();
  globalThis.fetch = (url, init) =>
    new Promise((_resolve, reject) => {
      init.signal.addEventListener("abort", () => reject(init.signal.reason));
    });
  const pending = getJson("/api/never", { signal: controller.signal, timeoutMs: 60_000 });
  controller.abort();
  const result = await pending;
  assert.equal(result.ok, false);
  assert.equal(result.status, 0);
});
