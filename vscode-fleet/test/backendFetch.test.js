// Run with: npm test (compiles first). The backend fetch helper, against a real local server: one that never answers,
// one that answers, one that refuses the connection. Ports are chosen by the system (port 0), never fixed.
const test = require("node:test");
const assert = require("node:assert/strict");
const http = require("node:http");
require("./support/vscodeHarness.js");
const { backendFetch } = require("../out/backend.js");

// A server that takes each request and never answers it.
async function silentServer() {
  const received = [];
  const server = http.createServer((request) => {
    received.push(request.url);
  });
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  return {
    url: `http://127.0.0.1:${server.address().port}/`,
    received,
    close: () =>
      new Promise((resolve) => {
        server.closeAllConnections();
        server.close(() => resolve());
      }),
  };
}

async function answeringServer(respond) {
  const server = http.createServer((request, response) => respond(request, response));
  await new Promise((resolve) => server.listen(0, "127.0.0.1", resolve));
  return {
    url: `http://127.0.0.1:${server.address().port}/`,
    close: () =>
      new Promise((resolve) => {
        server.closeAllConnections();
        server.close(() => resolve());
      }),
  };
}

test("a server that never answers: the call ends after the timeout with a timeout error", async () => {
  const server = await silentServer();
  try {
    const started = Date.now();
    await assert.rejects(backendFetch(server.url, {}, 200), (error) => {
      assert.equal(error.name, "TimeoutError");
      assert.match(error.message, /did not answer within/);
      return true;
    });
    const elapsed = Date.now() - started;
    assert.ok(elapsed >= 180, `ended too early after ${elapsed} ms`);
    assert.ok(elapsed < 5000, `ended too late after ${elapsed} ms`);
    assert.equal(server.received.length, 1, "the request did reach the server");
  } finally {
    await server.close();
  }
});

test("a caller's abort ends the call at once with the caller's own reason", async () => {
  const server = await silentServer();
  try {
    const caller = new AbortController();
    const reason = new Error("the caller stopped");
    setTimeout(() => caller.abort(reason), 20);
    await assert.rejects(backendFetch(server.url, { signal: caller.signal }, 60000), (error) => error === reason);
  } finally {
    await server.close();
  }
});

test("a caller signal that is already aborted ends the call with its reason", async () => {
  const caller = new AbortController();
  const reason = new Error("stopped before it began");
  caller.abort(reason);
  await assert.rejects(backendFetch("http://127.0.0.1:9/", { signal: caller.signal }, 60000), (error) => error === reason);
});

test("an answer that comes in time is returned, and nothing is thrown for a status that is not ok", async () => {
  const server = await answeringServer((request, response) => {
    if (request.url === "/missing") {
      response.writeHead(404, { "content-type": "text/plain" });
      response.end("no such plan");
      return;
    }
    response.writeHead(200, { "content-type": "application/json" });
    response.end(JSON.stringify([{ id: "a" }]));
  });
  try {
    const ok = await backendFetch(server.url, {}, 60000);
    assert.equal(ok.status, 200);
    assert.deepEqual(await ok.json(), [{ id: "a" }]);

    const missing = await backendFetch(`${server.url}missing`, {}, 60000);
    assert.equal(missing.status, 404);
    assert.equal(await missing.text(), "no such plan");
  } finally {
    await server.close();
  }
});

test("a refused connection is thrown as a network error, not as a timeout", async () => {
  // Find a free port, then close it again so that nothing listens there.
  const probe = await answeringServer(() => {});
  const port = new URL(probe.url).port;
  await probe.close();
  await assert.rejects(backendFetch(`http://127.0.0.1:${port}/`, {}, 5000), (error) => {
    assert.notEqual(error.name, "TimeoutError");
    return true;
  });
});
