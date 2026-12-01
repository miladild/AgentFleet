import assert from "node:assert/strict";
import { test } from "node:test";
import { edgeKind, parallelSiblings, showsRouteChips, stepFooter } from "./pipelineStepModel.ts";

const step = (overrides) => ({ id: 1, title: "Step", status: "pending", attempts: 0, note: null, verify: null, parallelGroup: null, ...overrides });

test("a running step shows its last action, or that it is thinking", () => {
  assert.equal(stepFooter(step({ status: "running" }), undefined, [], undefined), "thinking…");
  assert.equal(stepFooter(step({ status: "running" }), { lastAction: "editing a file" }, [], undefined), "editing a file");
});

test("a finished step says whether it passed on the first attempt or a later one", () => {
  assert.equal(stepFooter(step({ status: "done", attempts: 1 }), undefined, [], undefined), "passed its check");
  assert.equal(stepFooter(step({ status: "done", attempts: 3 }), undefined, [], undefined), "passed on attempt 3");
});

test("a step the user skipped is not described as checked", () => {
  const skipped = step({ status: "done", attempts: 1, note: "Skipped by the user" });
  assert.equal(stepFooter(skipped, undefined, [], undefined), "skipped by you, not checked");
  assert.equal(showsRouteChips(skipped), false);
});

test("a failed or parked step shows the failure reason, then the note, then a default", () => {
  assert.equal(stepFooter(step({ status: "failed" }), undefined, [], { short: "Tests failed", hint: "" }), "Tests failed");
  assert.equal(stepFooter(step({ status: "failed", note: "Note" }), undefined, [], undefined), "Note");
  assert.equal(stepFooter(step({ status: "failed" }), undefined, [], undefined), "check failed");
  assert.equal(stepFooter(step({ status: "parked" }), undefined, [], undefined), "parked");
});

test("a pending step names what it waits on, then its check, then says it waits", () => {
  assert.equal(stepFooter(step({ status: "pending" }), undefined, [2, 3], undefined), "waiting on #2 #3");
  assert.equal(stepFooter(step({ status: "pending", verify: "unit tests" }), undefined, [], undefined), "check: unit tests");
  assert.equal(stepFooter(step({ status: "pending" }), undefined, [], undefined), "waiting");
});

test("route chips show only for steps that have started, and not for pending ones", () => {
  assert.equal(showsRouteChips(step({ status: "pending" })), false);
  assert.equal(showsRouteChips(step({ status: "running" })), true);
  assert.equal(showsRouteChips(step({ status: "parked" })), true);
});

test("steps in the same parallel group are each other's siblings", () => {
  const stages = [[
    step({ id: 1, parallelGroup: "g" }),
    step({ id: 2, parallelGroup: "g" }),
    step({ id: 3, parallelGroup: null }),
  ]];
  assert.deepEqual([...parallelSiblings(stages)], [[1, [2]], [2, [1]], [3, []]]);
});

test("an edge is hot while its target runs after a done source, done once its target has moved on", () => {
  const placed = (status) => ({ step: step({ status }), x: 0, y: 0, stage: 0 });
  assert.equal(edgeKind({ from: placed("done"), to: placed("running"), d: "" }), "hot");
  assert.equal(edgeKind({ from: placed("running"), to: placed("done"), d: "" }), "done");
  assert.equal(edgeKind({ from: placed("done"), to: placed("pending"), d: "" }), "");
  assert.equal(edgeKind({ from: placed("done"), to: placed("failed"), d: "" }), "done");
});
