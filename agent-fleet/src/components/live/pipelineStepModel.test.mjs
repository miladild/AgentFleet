import assert from "node:assert/strict";
import { test } from "node:test";
import { edgeKind, isActivationKey, parallelSiblings, retryLabel, sameStepCard, showsRouteChips, statusChangeText, stepFooter } from "./pipelineStepModel.ts";

test("a step card is activated by Enter and by Space, like a button, and not by other keys", () => {
  assert.equal(isActivationKey("Enter"), true);
  assert.equal(isActivationKey(" "), true);
  assert.equal(isActivationKey("Spacebar"), true);
  assert.equal(isActivationKey("Tab"), false);
  assert.equal(isActivationKey("a"), false);
});

test("the screen-reader announcement names only steps whose status changed, and nothing on the first list", () => {
  const steps = [step({ id: 1, title: "Build", status: "done" }), step({ id: 2, title: "Test", status: "running" })];
  assert.equal(statusChangeText(new Map(), steps), "");
  assert.equal(statusChangeText(new Map([[1, "done"], [2, "running"]]), steps), "");
  assert.equal(statusChangeText(new Map([[1, "running"], [2, "pending"]]), steps), "Step 1, Build: passed. Step 2, Test: running.");
  assert.equal(statusChangeText(new Map([[1, "done"]]), steps), "");
});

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

test("a step the run started over says so rather than looking like a first-time pass", () => {
  assert.equal(stepFooter(step({ status: "done", attempts: 1 }), { retries: 1 }, [], undefined), "passed its check after it was retried");
  assert.equal(stepFooter(step({ status: "done", attempts: 2 }), { retries: 2 }, [], undefined), "passed on attempt 2 after it was retried ×2");
  assert.equal(stepFooter(step({ status: "done", attempts: 1 }), { retries: 0 }, [], undefined), "passed its check");
  assert.equal(retryLabel(1), "retried");
});
test("a step card is not redrawn for props that were rebuilt with the same values, and is for any change", () => {
  const onSelect = () => {};
  const props = () => ({
    placed: { step: step({ status: "running" }), x: 18, y: 18, stage: 0 },
    siblings: [2],
    waiting: [],
    activity: { node: "a", lastAction: "reading", toolCalls: 1 },
    failure: undefined,
    selected: false,
    onSelect,
  });
  assert.equal(sameStepCard(props(), props()), true);
  assert.equal(sameStepCard(props(), { ...props(), activity: { node: "a", lastAction: "editing", toolCalls: 2 } }), false);
  assert.equal(sameStepCard(props(), { ...props(), placed: { ...props().placed, x: 320 } }), false);
  assert.equal(sameStepCard(props(), { ...props(), selected: true }), false);
  assert.equal(sameStepCard(props(), { ...props(), failure: { short: "check failed", hint: "retry" } }), false);
  assert.equal(sameStepCard(props(), { ...props(), onSelect: () => {} }), false);
});
