import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { registerTsResolver } from "../../../components/shared/tsResolver.mjs";

registerTsResolver();
const route = await import("./[[...path]]/route.ts");

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
});

const LOCAL = { host: "localhost:3000", origin: "http://localhost:3000", "x-forwarded-for": "127.0.0.1" };
const params = (path) => ({ params: Promise.resolve({ path: path === "" ? undefined : path.split("/") }) });

function send(method, path, headers = LOCAL, body = "{}") {
  const request = new Request(`http://web/api/engines/${path}?x=1`, { method, headers, body: method === "GET" ? undefined : body });
  return route[method](request, params(path));
}

/** Records every request the route sends to the backend and answers each with the given response. */
function backendAnswers(answer = () => Response.json({})) {
  const sent = [];
  globalThis.fetch = async (url, init) => {
    const target = new URL(String(url));
    sent.push({ path: target.pathname + target.search, method: init?.method, body: init?.body });
    return answer();
  };
  return sent;
}

test("the engine reads are passed on without the query, also for a browser on another computer", async () => {
  const sent = backendAnswers();
  const remote = { host: "192.0.2.10:3000", "x-forwarded-for": "192.0.2.20" };
  for (const headers of [LOCAL, remote]) {
    assert.equal((await send("GET", "", headers)).status, 200);
    assert.equal((await send("GET", "jobs", headers)).status, 200);
  }
  assert.deepEqual(sent.map((s) => s.path), ["/api/engines", "/api/engines/jobs", "/api/engines", "/api/engines/jobs"]);
});

test("a confirmation, a job start and a cancel from this computer are passed on with their body", async () => {
  const sent = backendAnswers(() => Response.json({ id: "job-1" }, { status: 202 }));
  const body = JSON.stringify({ machine: "worker", engine: "ollama", action: "install" });
  for (const path of ["confirm", "jobs", "jobs/job-1/cancel"]) {
    assert.equal((await send("POST", path, LOCAL, body)).status, 202, path);
  }
  assert.deepEqual(sent.map((s) => s.path), ["/api/engines/confirm", "/api/engines/jobs", "/api/engines/jobs/job-1/cancel"]);
  assert.ok(sent.every((s) => s.method === "POST" && s.body === body));
});

test("this computer is recognised by each of its loopback addresses", async () => {
  backendAnswers();
  const cases = [
    { host: "127.0.0.1:3000", "x-forwarded-for": "127.0.0.1" },
    { host: "[::1]:3000", origin: "http://[::1]:3000", "x-forwarded-for": "::1" },
    { host: "LOCALHOST:3000", "x-forwarded-for": "::ffff:127.0.0.1" },
  ];
  for (const headers of cases) assert.equal((await send("POST", "confirm", headers)).status, 200, JSON.stringify(headers));
});

test("a request from another computer that would change something is refused and never sent to the backend", async () => {
  const sent = backendAnswers();
  const cases = [
    { ...LOCAL, host: "192.0.2.10:3000", origin: "http://192.0.2.10:3000", "x-forwarded-for": "192.0.2.20" },
    { ...LOCAL, host: "192.0.2.10:3000" },
    { ...LOCAL, host: "hub.example:3000" },
    { ...LOCAL, host: "127.evil.example" },
    { ...LOCAL, origin: "http://192.0.2.20" },
    { ...LOCAL, origin: "null" },
    { ...LOCAL, "x-forwarded-for": "192.0.2.20" },
    { ...LOCAL, "x-forwarded-for": "127.0.0.1, 192.0.2.20" },
    { host: "localhost:3000" },
    { "x-forwarded-for": "127.0.0.1" },
  ];
  for (const headers of cases) {
    for (const path of ["confirm", "jobs", "jobs/job-1/cancel"]) {
      const res = await send("POST", path, headers);
      assert.equal(res.status, 403, JSON.stringify(headers));
      assert.match((await res.json()).error, /from the computer that runs the fleet/);
    }
  }
  assert.deepEqual(sent, []);
});

test("other paths, and a path under the wrong method, get a 404 and are never sent", async () => {
  const sent = backendAnswers();
  for (const path of ["confirm", "jobs/job-1", "jobs/job-1/cancel", "../plans", "other"]) assert.equal((await send("GET", path)).status, 404, path);
  for (const path of ["", "jobs/job-1", "jobs/../cancel", "jobs/a b/cancel", "jobs/job-1/cancel/x"]) {
    assert.equal((await send("POST", path)).status, 404, path);
  }
  assert.deepEqual(sent, []);
});

test("the backend's refusal keeps its status and sentence, a large body is refused, and a silent backend gives a 502", async () => {
  const sent = backendAnswers(() => Response.json({ error: "A job is already running." }, { status: 409 }));
  const refused = await send("POST", "jobs");
  assert.equal(refused.status, 409);
  assert.equal((await refused.json()).error, "A job is already running.");

  assert.equal((await send("POST", "jobs", LOCAL, "x".repeat(5000))).status, 413);
  assert.equal(sent.length, 1);

  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };
  assert.equal((await send("POST", "jobs")).status, 502);
});

test("nothing is installed while the web UI is open to the network, whatever the headers say", async () => {
  const sent = backendAnswers();
  const before = process.env.FLEET_WEB_HOST;
  try {
    for (const host of ["0.0.0.0", "::", "192.0.2.10"]) {
      process.env.FLEET_WEB_HOST = host;
      assert.equal((await send("POST", "jobs")).status, 403, host);
    }
    assert.equal(sent.length, 0);
    for (const host of ["127.0.0.1", "::1", "localhost", ""]) {
      process.env.FLEET_WEB_HOST = host;
      assert.equal((await send("POST", "jobs")).status, 200, host);
    }
  } finally {
    if (before === undefined) delete process.env.FLEET_WEB_HOST;
    else process.env.FLEET_WEB_HOST = before;
  }
});
