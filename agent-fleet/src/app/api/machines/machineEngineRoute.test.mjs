import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { registerTsResolver } from "../../../components/shared/tsResolver.mjs";

registerTsResolver();
const route = await import("./[name]/engine/route.ts");

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
});

const context = (name) => ({ params: Promise.resolve({ name }) });

/** Records every request the route sends to the backend and answers each with the given response. */
function backendAnswers(answer) {
  const sent = [];
  globalThis.fetch = async (url, init) => {
    const target = new URL(String(url));
    sent.push({ path: target.pathname, search: target.search, method: init?.method, body: init?.body, headers: init?.headers });
    return answer();
  };
  return sent;
}

test("a start press is sent to the backend as a POST with the machine's name in the path and nothing else", async () => {
  const sent = backendAnswers(() => Response.json({ started: true, message: "Started." }));
  const request = new Request("http://web/api/machines/fast/engine?program=cmd.exe&url=http://203.0.113.9:19239", {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify({ program: "cmd.exe", arguments: ["/c", "calc"], folder: "C:\\Windows" }),
  });

  const res = await route.POST(request, context("fast"));

  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { started: true, message: "Started." });
  assert.equal(sent.length, 1);
  assert.equal(sent[0].method, "POST");
  assert.equal(sent[0].path, "/api/machines/fast/engine");
  assert.equal(sent[0].search, "");
  assert.equal(sent[0].body, undefined);
  assert.equal(sent[0].headers, undefined);
});

test("the question whether the engine can be started is a GET that sends nothing but the name", async () => {
  const sent = backendAnswers(() => Response.json({ canStart: true, version: "0.4.6" }));

  const res = await route.GET(new Request("http://web/api/machines/fast/engine?refresh=true"), context("fast"));

  assert.deepEqual(await res.json(), { canStart: true, version: "0.4.6" });
  assert.equal(sent[0].method, "GET");
  assert.equal(sent[0].path, "/api/machines/fast/engine");
  assert.equal(sent[0].search, "");
});

test("the backend's refusals and failures reach the page with their status and sentence", async () => {
  backendAnswers(() => Response.json({ error: 'Did not start Junie Local for machine "fast": it already answers.' }, { status: 409 }));
  const refused = await route.POST(new Request("http://web/api/machines/fast/engine", { method: "POST" }), context("fast"));
  assert.equal(refused.status, 409);
  assert.equal((await refused.json()).error, 'Did not start Junie Local for machine "fast": it already answers.');

  backendAnswers(() => Response.json({ error: "Could not start." }, { status: 502 }));
  const failed = await route.POST(new Request("http://web/api/machines/fast/engine", { method: "POST" }), context("fast"));
  assert.equal(failed.status, 502);
});

test("a name that is not a machine name is refused and never sent to the backend", async () => {
  const sent = backendAnswers(() => Response.json({}));
  for (const name of ["", "Fast", "-fast", "fast engine", "../x", "a/b", "http://203.0.113.9:19239", "a".repeat(33), "junie-local.exe"]) {
    const post = await route.POST(new Request("http://web/api/machines/x/engine", { method: "POST" }), context(name));
    const get = await route.GET(new Request("http://web/api/machines/x/engine"), context(name));
    assert.equal(post.status, 404, `POST ${name}`);
    assert.equal(get.status, 404, `GET ${name}`);
  }
  assert.deepEqual(sent, []);
});

test("a backend that does not answer gives a 502 with a sentence, for the start and for the question", async () => {
  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };

  const post = await route.POST(new Request("http://web/api/machines/fast/engine", { method: "POST" }), context("fast"));
  const get = await route.GET(new Request("http://web/api/machines/fast/engine"), context("fast"));

  assert.equal(post.status, 502);
  assert.equal(get.status, 502);
  assert.match((await post.json()).error, /Could not reach the backend/);
});
