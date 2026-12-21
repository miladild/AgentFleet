import assert from "node:assert/strict";
import { afterEach, test } from "node:test";
import { registerTsResolver } from "../../../components/shared/tsResolver.mjs";

registerTsResolver();
const current = await import("./current/route.ts");
const planning = await import("./planning/[contextId]/route.ts");
const { toTurnLine } = await import("./liveEventText.ts");

const realFetch = globalThis.fetch;
afterEach(() => {
  globalThis.fetch = realFetch;
});

/** Answers each backend path with the first handler whose pattern matches it; anything else is a 404. */
function backendAnswers(routes) {
  globalThis.fetch = async (url) => {
    const path = new URL(String(url)).pathname + new URL(String(url)).search;
    for (const [pattern, answer] of routes) if (pattern.test(path)) return answer(path);
    return new Response("not found", { status: 404 });
  };
}

const CONTEXT = "0123abcd-0123-4567-89ab-0123456789ab";

test("the current-target route answers 502 when the backend does not answer, not 'nothing to show'", async () => {
  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };
  const res = await current.GET(new Request("http://web/api/live/current"));
  assert.equal(res.status, 502);
  assert.equal((await res.json()).error, "Could not reach the backend.");
});

test("the current-target route still answers 'none' when the backend has no plans", async () => {
  backendAnswers([
    [/^\/api\/plans$/, () => Response.json([])],
    [/^\/api\/contexts$/, () => Response.json([])],
  ]);
  const res = await current.GET(new Request("http://web/api/live/current"));
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { kind: "none" });
});

test("the planning route says the conversation is gone only on the backend's 404", async () => {
  backendAnswers([]);
  const res = await planning.GET(new Request(`http://web/api/live/planning/${CONTEXT}`), { params: Promise.resolve({ contextId: CONTEXT }) });
  assert.equal(res.status, 404);
  assert.equal((await res.json()).error, "This conversation no longer exists.");
});

test("the planning route answers 502 when the backend is down", async () => {
  globalThis.fetch = async () => {
    throw new TypeError("fetch failed");
  };
  const res = await planning.GET(new Request(`http://web/api/live/planning/${CONTEXT}`), { params: Promise.resolve({ contextId: CONTEXT }) });
  assert.equal(res.status, 502);
  assert.equal((await res.json()).error, "Could not reach the backend.");
});

test("the planning route reads the turn's events from the cursor and says when more are waiting", async () => {
  const at = "2026-10-05T00:00:00Z";
  const mark = { id: 5, contextId: CONTEXT, taskId: null, kind: "run-input", actor: "user", agent: null, node: null, atUtc: at, payload: { text: "plan it" } };
  const asked = [];
  backendAnswers([
    [/kind=run-input/, () => Response.json([mark])],
    [/kind=tool-call/, () => Response.json([])],
    [/afterEventId=/, (path) => {
      asked.push(path);
      return Response.json(Array.from({ length: 500 }, (_, index) => ({ ...mark, id: 21 + index, kind: "message" })));
    }],
  ]);
  const res = await planning.GET(new Request(`http://web/api/live/planning/${CONTEXT}?after=20`), { params: Promise.resolve({ contextId: CONTEXT }) });
  const body = await res.json();
  assert.equal(res.status, 200);
  assert.match(asked[0], /afterEventId=20&limit=500/);
  assert.equal(body.more, true);
  assert.equal(body.nextAfter, 520);
});

test("a command result with a negative exit code is not shown as a success", () => {
  const result = (text) => ({ id: 1, contextId: CONTEXT, taskId: null, kind: "tool-result", actor: "tool", agent: null, node: null, atUtc: "2026-10-05T00:00:00Z", payload: { result: text } });
  assert.equal(toTurnLine(result("Exit code: -1 --- stdout --- killed"), null).ok, false);
  assert.equal(toTurnLine(result("Exit code: 2 --- stdout --- failed"), null).ok, false);
  assert.equal(toTurnLine(result("Exit code: 0 --- stdout --- ok"), null).ok, true);
});

test("the sessions route asks the backend once when the plan list names each plan's conversation, or says it has none", async () => {
  const sessions = await import("./sessions/route.ts");
  const row = { id: "a", title: "A", status: "done", stepsDone: 1, stepsTotal: 2, updatedUtc: "2026-10-05T00:00:00Z" };
  const asked = [];
  backendAnswers([
    [/./, (path) => {
      asked.push(path);
      return Response.json([{ ...row, contextId: CONTEXT }, { ...row, id: "b", contextId: null }]);
    }],
  ]);
  const res = await sessions.GET();
  assert.deepEqual(asked, ["/api/plans?limit=25"]);
  assert.deepEqual(await res.json(), [{ contextId: CONTEXT, planId: "a", title: "A", status: "done", stepsDone: 1, stepsTotal: 2 }]);
});

test("the live route sends a mark with each full answer and only the mark when the page holds that answer", async () => {
  const live = await import("./[id]/route.ts");
  const id = "0123456789abcdef0123456789abcdef";
  let plan = { id, title: "t", status: "running", contextId: null, workingDirectory: null, events: [] };
  let nodes = [{ name: "m1", up: true }];
  backendAnswers([
    [new RegExp(`^/api/plans/${id}`), () => Response.json(plan)],
    [/^\/api\/fleet-status/, () => Response.json({ nodes })],
  ]);
  const read = (etag) => live.GET(new Request(`http://web/api/live/${id}?after=0${etag ? `&etag=${etag}` : ""}`), { params: Promise.resolve({ id }) });

  const first = await (await read("")).json();
  assert.match(first.mark, /^[0-9a-f]{16}$/);
  assert.equal(first.plan.id, id);
  assert.ok(first.serverTime);

  const same = await (await read(first.mark)).json();
  assert.deepEqual(Object.keys(same).sort(), ["mark", "serverTime", "unchanged"]);
  assert.equal(same.unchanged, true);
  assert.equal(same.mark, first.mark);

  const stale = await (await read("0000000000000000")).json();
  assert.equal(stale.unchanged, undefined);
  assert.equal(stale.mark, first.mark);

  nodes = [{ name: "m1", up: false }];
  const changed = await (await read(first.mark)).json();
  assert.equal(changed.unchanged, undefined);
  assert.notEqual(changed.mark, first.mark);
  assert.deepEqual(changed.nodes, nodes);
});

test("the demo answer carries no mark, so the page never sends one back for it", async () => {
  const live = await import("./[id]/route.ts");
  const res = await live.GET(new Request("http://web/api/live/demo?after=0&etag=abc"), { params: Promise.resolve({ id: "demo" }) });
  const body = await res.json();
  assert.equal(body.mark, undefined);
  assert.equal(body.unchanged, undefined);
});
