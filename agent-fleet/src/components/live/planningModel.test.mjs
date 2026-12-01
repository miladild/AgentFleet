import assert from "node:assert/strict";
import { test } from "node:test";
import { planningLogLines, planningSummary } from "./planningModel.ts";

const event = (id, kind, extra = {}) => ({ id, at: "2026-10-05T00:00:00Z", step: null, kind, node: null, text: `e${id}`, ...extra });

test("log lines take the planner's machine for events without one", () => {
  const lines = planningLogLines([
    event(1, "route", { node: "alpha" }),
    event(2, "tool-call"),
    event(3, "tool-result", { ok: false }),
    event(4, "plan-transition"),
  ]);
  assert.deepEqual(lines.map((line) => [line.node, line.tone]), [
    ["alpha", "dim"],
    ["alpha", "info"],
    ["alpha", "bad"],
    [null, "good"],
  ]);
});

test("summary counts reads and model calls and names the latest tool call", () => {
  const turn = { startedAt: "2026-10-05T00:00:00Z", lastAt: "2026-10-05T00:00:00Z", planId: null, ended: false };
  const summary = planningSummary(turn, [event(1, "route", { node: "beta" }), event(2, "tool-call")], [{ name: "beta", model: "m", ready: true }]);
  assert.equal(summary.working, true);
  assert.equal(summary.planner, "beta");
  assert.equal(summary.model, "m");
  assert.equal(summary.reads, 1);
  assert.equal(summary.calls, 1);
  assert.equal(summary.latest, 2);
  assert.equal(summary.state, "reading");
  assert.equal(summary.since, null);
});

test("summary without a turn waits for a request", () => {
  const summary = planningSummary(null, [], []);
  assert.equal(summary.working, false);
  assert.equal(summary.planner, "hub");
  assert.equal(summary.state, "waiting for a request");
  assert.equal(summary.latest, -1);
});
