import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { getResponse, getJson, sendJson } from "./apiClient.ts";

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

const JSON_HEADERS = { "content-type": "application/json" };

test("sendJson with a body sends the method, the JSON content type and the body", async () => {
  const calls = stubFetch(() => new Response(null, { status: 204 }));
  await sendJson("/api/fleet-config", "PUT", { chatApprovals: true, levels: [1] });
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "/api/fleet-config");
  assert.deepEqual(calls[0].init, { method: "PUT", headers: JSON_HEADERS, body: '{"chatApprovals":true,"levels":[1]}' });
});

test("sendJson without a body sends the method and nothing else", async () => {
  const calls = stubFetch(() => new Response(null, { status: 204 }));
  await sendJson("/api/sessions/s1", "DELETE");
  assert.deepEqual(calls[0].init, { method: "DELETE" });
  assert.equal("headers" in calls[0].init, false);
  assert.equal("body" in calls[0].init, false);
});

test("sendJson with an explicit undefined body is the same as no body", async () => {
  const calls = stubFetch(() => new Response(null, { status: 204 }));
  await sendJson("/api/x", "POST", undefined);
  assert.deepEqual(calls[0].init, { method: "POST" });
});

test("sendJson sends null as the JSON null, since only undefined means no body", async () => {
  const calls = stubFetch(() => new Response(null, { status: 204 }));
  await sendJson("/api/x", "POST", null);
  assert.deepEqual(calls[0].init, { method: "POST", headers: JSON_HEADERS, body: "null" });
});

test("sendJson passes the other request options through", async () => {
  const controller = new AbortController();
  const calls = stubFetch(() => new Response(null, { status: 204 }));
  await sendJson("/api/x", "POST", { a: 1 }, { signal: controller.signal, cache: "no-store" });
  assert.deepEqual(calls[0].init, { method: "POST", headers: JSON_HEADERS, body: '{"a":1}', signal: controller.signal, cache: "no-store" });
});

test("sendJson returns the promise from fetch unchanged", async () => {
  const response = new Response(null, { status: 204 });
  stubFetch(() => response);
  assert.equal(await sendJson("/api/x", "DELETE"), response);
});

test("sendJson throws when fetch throws, and rejects when fetch rejects", async () => {
  globalThis.fetch = () => {
    throw new TypeError("fetch failed");
  };
  assert.throws(() => sendJson("/api/x", "POST", {}), TypeError);
  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };
  await assert.rejects(sendJson("/api/x", "POST", {}), TypeError);
});

test("sendJson sends a PATCH with the JSON content type and the body", async () => {
  const calls = stubFetch(() => new Response(null, { status: 200 }));
  await sendJson("/api/fleet-config/nodes/hub/context", "PATCH", { contextLength: 16384, ifVersion: "v3" });
  assert.equal(calls[0].url, "/api/fleet-config/nodes/hub/context");
  assert.deepEqual(calls[0].init, { method: "PATCH", headers: JSON_HEADERS, body: '{"contextLength":16384,"ifVersion":"v3"}' });
});

test("sendJson sends a PATCH without a body as the method alone", async () => {
  const calls = stubFetch(() => new Response(null, { status: 200 }));
  await sendJson("/api/x", "PATCH", undefined, { cache: "no-store" });
  assert.deepEqual(calls[0].init, { method: "PATCH", cache: "no-store" });
});

test("get sends the path with exactly the options given", async () => {
  const calls = stubFetch(() => new Response("ok"));
  await getResponse("/api/usage-guide");
  assert.equal(calls[0].url, "/api/usage-guide");
  assert.equal(calls[0].init, undefined);
  await getResponse("/api/fleet-status", { cache: "no-store" });
  assert.deepEqual(calls[1].init, { cache: "no-store" });
});

test("get returns the fetch promise unchanged", async () => {
  const response = new Response("text", { status: 200 });
  stubFetch(() => response);
  assert.equal(await getResponse("/api/x"), response);
});

test("get returns an answer that is not ok as it is, with its body", async () => {
  stubFetch(() => new Response("no such log", { status: 404 }));
  const response = await getResponse("/api/x");
  assert.equal(response.ok, false);
  assert.equal(response.status, 404);
  assert.equal(await response.text(), "no such log");
});

test("get throws when fetch throws, and rejects when fetch rejects", async () => {
  globalThis.fetch = () => {
    throw new TypeError("fetch failed");
  };
  assert.throws(() => getResponse("/api/x"), TypeError);
  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };
  await assert.rejects(getResponse("/api/x"), TypeError);
});
