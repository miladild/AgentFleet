import assert from "node:assert/strict";
import { test } from "node:test";
import {
  CATCH_UP_MS,
  FAST_MS,
  FINAL_MAX_MS,
  MAX_RETRY_MS,
  SLOW_MS,
  WAITING_MS,
  followNext,
  isUnchangedAnswer,
  markFrom,
  planPollDelay,
  planningCursor,
  readFailure,
  retryDelay,
  runLogMark,
  serverOffset,
  withHeldRunLog,
} from "./liveFeedPolicy.ts";

const plan = (planId) => ({ kind: "plan", planId, status: "running", title: "t", contextId: null });
const event = (id) => ({ id, at: "2026-10-05T00:00:00Z", step: null, node: null, kind: "route", text: `e${id}` });
const runEvent = (atUtc, kind = "attempt-started") => ({ atUtc, kind, stepId: 1, attempt: 1, tier: null, node: null, detail: "" });

test("a running plan is read every two seconds, one waiting for a person less often, a finished one slowly", () => {
  assert.equal(planPollDelay("running", false), FAST_MS);
  assert.equal(planPollDelay("approved", false), FAST_MS);
  assert.equal(planPollDelay("blocked", false), WAITING_MS);
  assert.equal(planPollDelay("awaiting-approval", false), WAITING_MS);
  assert.equal(planPollDelay("done", false), SLOW_MS);
  assert.equal(planPollDelay("rejected", false), SLOW_MS);
});

test("a finished plan with nothing new is read less and less often, up to a minute", () => {
  assert.equal(planPollDelay("done", false, 1), SLOW_MS);
  assert.equal(planPollDelay("done", false, 2), SLOW_MS * 2);
  assert.equal(planPollDelay("rejected", false, 20), FINAL_MAX_MS);
  assert.equal(planPollDelay("running", false, 20), FAST_MS);
  assert.equal(planPollDelay("blocked", false, 20), WAITING_MS);
});

test("the run log mark reads the times as the backend writes them", () => {
  const events = [
    { atUtc: "2026-01-02T03:04:05+00:00", kind: "a" },
    { atUtc: "2026-01-02T03:04:06.1234567+00:00", kind: "b" },
  ];
  assert.equal(runLogMark(events), "2|2026-01-02T03:04:05+00:00|2026-01-02T03:04:06.1234567+00:00|b");
});

test("a full page of the record is followed by the next one at once, whatever the plan's status", () => {
  assert.equal(planPollDelay("done", true), CATCH_UP_MS);
});

test("retries after failed reads wait longer each time, up to a ceiling", () => {
  assert.equal(retryDelay(1), 2000);
  assert.equal(retryDelay(2), 4000);
  assert.equal(retryDelay(3), 8000);
  assert.equal(retryDelay(20), MAX_RETRY_MS);
});

test("a 404 is final and carries the server's text; other failures are passing", () => {
  assert.deepEqual(readFailure(404, { error: "This plan no longer exists." }, "x"), { gone: true, error: "This plan no longer exists." });
  assert.deepEqual(readFailure(502, { error: "Could not reach the backend." }, "x"), { gone: false, error: "Could not reach the backend." });
  assert.deepEqual(readFailure(500, null, "Could not load the plan."), { gone: false, error: "Could not load the plan." });
  assert.deepEqual(readFailure(503, { error: "  " }, "fallback"), { gone: false, error: "fallback" });
});

test("a failed answer of the current-target route keeps the view that is shown", () => {
  const shown = plan("a");
  assert.equal(followNext(shown, false, { error: "Could not reach the backend." }), shown);
  assert.equal(followNext(shown, false, null), shown);
  assert.equal(followNext(null, false, null), null);
});

test("the same target keeps the view; a different one replaces it", () => {
  const shown = plan("a");
  assert.equal(followNext(shown, true, plan("a")), shown);
  assert.deepEqual(followNext(shown, true, plan("b")), plan("b"));
  assert.deepEqual(followNext(shown, true, { kind: "none" }), { kind: "none" });
  const planning = { kind: "planning", contextId: "c", title: "t", ended: false };
  assert.equal(followNext(planning, true, { ...planning, ended: true }), planning);
});

test("the run log's mark changes when an entry is added or the oldest is trimmed off", () => {
  const log = [runEvent("2026-10-05T00:00:01Z"), runEvent("2026-10-05T00:00:02Z")];
  const mark = runLogMark(log);
  assert.equal(runLogMark([...log]), mark);
  assert.notEqual(runLogMark([...log, runEvent("2026-10-05T00:00:03Z")]), mark);
  assert.notEqual(runLogMark([log[1], runEvent("2026-10-05T00:00:03Z")]), mark);
  assert.equal(runLogMark(undefined), runLogMark([]));
});

test("a plan whose run log was left out keeps the run log already held, as the same array", () => {
  const held = { id: "p", status: "running", events: [runEvent("2026-10-05T00:00:01Z")] };
  const next = { id: "p", status: "blocked" };
  const merged = withHeldRunLog(held, next, true);
  assert.equal(merged.status, "blocked");
  assert.equal(merged.events, held.events);
  const changed = { id: "p", status: "running", events: [] };
  assert.equal(withHeldRunLog(held, changed, false), changed);
  assert.equal(withHeldRunLog(null, next, true), next);
});

test("the planning cursor follows the fresh events and the server's own cursor", () => {
  const next = planningCursor({ after: 5, turnStart: 3 }, 3, [event(6), event(8)], 10);
  assert.deepEqual({ ...next, keep: next.keep.map((item) => item.id) }, { after: 10, turnStart: 3, reset: false, reread: false, keep: [6, 8] });
  assert.equal(planningCursor({ after: 5, turnStart: 3 }, 3, [], 0).after, 5);
});

test("a new turn that starts after the cursor starts a new picture with this read's events", () => {
  const next = planningCursor({ after: 5, turnStart: 3 }, 9, [event(9), event(11)], 12);
  assert.equal(next.reset, true);
  assert.equal(next.reread, false);
  assert.equal(next.after, 12);
  assert.deepEqual(next.keep.map((item) => item.id), [9, 11]);
});

test("a new turn whose start the cursor had already passed is read again from its start", () => {
  // The previous tick read the turn marks before the new turn started, then events of the new turn: they were dropped.
  const next = planningCursor({ after: 14, turnStart: 3 }, 10, [event(15)], 15);
  assert.deepEqual(next, { after: 9, turnStart: 10, reset: true, reread: true, keep: [] });
});

test("the server offset is server time minus the browser time the answer arrived at", () => {
  const now = Date.parse("2026-10-05T00:00:00Z");
  assert.equal(serverOffset("2026-10-05T00:00:03Z", now, 0), 3000);
  assert.equal(serverOffset("2026-10-04T23:59:58Z", now, 0), -2000);
});

test("a new offset within the network's jitter keeps the held one, a larger change replaces it", () => {
  const now = Date.parse("2026-10-05T00:00:00Z");
  assert.equal(serverOffset("2026-10-05T00:00:03.100Z", now, 3000), 3000);
  assert.equal(serverOffset("2026-10-05T00:00:02.900Z", now, 3000), 3000);
  assert.equal(serverOffset("2026-10-05T00:00:04Z", now, 3000), 4000);
  assert.equal(serverOffset("2026-10-05T00:00:00.100Z", now, 0), 0);
});

test("an answer without a readable server time keeps the held offset", () => {
  assert.equal(serverOffset(undefined, 0, 1234), 1234);
  assert.equal(serverOffset("not a time", 0, -50), -50);
  assert.equal(serverOffset(12345, 0, 7), 7);
});
test("the mark of a full answer is held; an answer without one holds nothing", () => {
  assert.equal(markFrom({ mark: "abc" }), "abc");
  assert.equal(markFrom({ plan: {} }), "");
  assert.equal(markFrom(null), "");
});

test("only the mark-only answer to the mark that was sent keeps the state held", () => {
  assert.equal(isUnchangedAnswer({ unchanged: true, mark: "abc", serverTime: "t" }, "abc"), true);
  assert.equal(isUnchangedAnswer({ unchanged: true, mark: "abc" }, ""), false);
  assert.equal(isUnchangedAnswer({ unchanged: true, mark: "other" }, "abc"), false);
  assert.equal(isUnchangedAnswer({ plan: {}, mark: "abc" }, "abc"), false);
  assert.equal(isUnchangedAnswer(null, "abc"), false);
});
