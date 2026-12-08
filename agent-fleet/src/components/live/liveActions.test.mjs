import assert from "node:assert/strict";
import { test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

registerTsResolver();
const { runPlanAction } = await import("./liveActions.ts");

function deps({ send, confirm = () => true } = {}) {
  const calls = { sent: [], alerts: [], acted: 0 };
  return {
    calls,
    deps: {
      send: async (path) => {
        calls.sent.push(path);
        return send(path);
      },
      confirm,
      alert: (message) => calls.alerts.push(message),
      acted: () => calls.acted++,
    },
  };
}

test("an action the web server never answered shows an error instead of failing silently", async () => {
  const { calls, deps: d } = deps({
    send: () => {
      throw new TypeError("fetch failed");
    },
  });
  const done = await runPlanAction("p1", "approve", undefined, d);
  assert.equal(done, false);
  assert.equal(calls.alerts.length, 1);
  assert.match(calls.alerts[0], /Could not approve the plan: the web server did not answer/);
  assert.equal(calls.acted, 0);
});

test("a refused action shows the backend's reason, or a default", async () => {
  const refused = deps({ send: () => Response.json({ error: "The plan is not blocked." }, { status: 409 }) });
  assert.equal(await runPlanAction("p1", "stop", undefined, refused.deps), false);
  assert.deepEqual(refused.calls.alerts, ["The plan is not blocked."]);

  const bare = deps({ send: () => new Response("oops", { status: 500 }) });
  await runPlanAction("p1", "stop", undefined, bare.deps);
  assert.deepEqual(bare.calls.alerts, ["Could not stop the plan."]);
});

test("an action that went through says so, so the feed reads again at once", async () => {
  const { calls, deps: d } = deps({ send: () => Response.json({}) });
  const step = { id: 4, title: "Build" };
  assert.equal(await runPlanAction("p1", "retry", step, d), true);
  assert.deepEqual(calls.sent, ["/api/plans/p1/retry?step=4"]);
  assert.equal(calls.acted, 1);
  assert.deepEqual(calls.alerts, []);
});

test("an action the person does not confirm is not sent", async () => {
  const { calls, deps: d } = deps({ send: () => Response.json({}), confirm: () => false });
  assert.equal(await runPlanAction("p1", "skip", { id: 2, title: "Lint" }, d), false);
  assert.deepEqual(calls.sent, []);
});
