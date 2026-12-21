import assert from "node:assert/strict";
import { test } from "node:test";
import { shareEqual } from "./shareEqual.ts";

test("an answer equal to the one held gives back the held value itself", () => {
  const held = { status: "running", steps: [{ id: 1, title: "a" }, { id: 2, title: "b" }], nodes: [] };
  const fresh = JSON.parse(JSON.stringify(held));
  assert.equal(shareEqual(held, fresh), held);
});

test("a change in one step keeps the other steps and the untouched branches", () => {
  const held = { status: "running", steps: [{ id: 1, status: "done" }, { id: 2, status: "running" }], events: [{ id: 7 }] };
  const fresh = JSON.parse(JSON.stringify(held));
  fresh.steps[1].status = "done";
  const result = shareEqual(held, fresh);
  assert.notEqual(result, held);
  assert.deepEqual(result, fresh);
  assert.equal(result.steps[0], held.steps[0]);
  assert.notEqual(result.steps[1], held.steps[1]);
  assert.equal(result.events, held.events);
});

test("items added to the end of a list keep the earlier items", () => {
  const held = [{ id: 1 }, { id: 2 }];
  const fresh = [{ id: 1 }, { id: 2 }, { id: 3 }];
  const result = shareEqual(held, fresh);
  assert.notEqual(result, held);
  assert.equal(result[0], held[0]);
  assert.equal(result[1], held[1]);
  assert.deepEqual(result, fresh);
});

test("a key that was added or dropped counts as a change", () => {
  const held = { a: 1, b: 2 };
  assert.deepEqual(shareEqual(held, { a: 1 }), { a: 1 });
  assert.notEqual(shareEqual(held, { a: 1 }), held);
  assert.deepEqual(shareEqual(held, { a: 1, b: 2, c: 3 }), { a: 1, b: 2, c: 3 });
  // Same number of keys, different names.
  assert.deepEqual(shareEqual(held, { a: 1, c: 2 }), { a: 1, c: 2 });
});

test("a key whose value is undefined is not taken for a missing key", () => {
  const held = { a: undefined };
  const result = shareEqual(held, { b: undefined });
  assert.deepEqual(Object.keys(result), ["b"]);
});

test("nothing held, or a different kind of value, gives back the new value", () => {
  const fresh = { a: [1] };
  assert.equal(shareEqual(null, fresh), fresh);
  assert.equal(shareEqual(undefined, fresh), fresh);
  assert.equal(shareEqual([1], fresh), fresh);
  assert.equal(shareEqual({ a: 1 }, [1]).length, 1);
  assert.equal(shareEqual(1, 2), 2);
  assert.equal(shareEqual("x", "x"), "x");
  assert.ok(Number.isNaN(shareEqual(Number.NaN, Number.NaN)));
});

test("objects that are not plain data are never merged", () => {
  const held = { at: new Date(0) };
  const fresh = { at: new Date(0) };
  const result = shareEqual(held, fresh);
  assert.equal(result.at, fresh.at);
  assert.notEqual(result, held);
});

test("the new value is never changed", () => {
  const held = { list: [{ id: 1 }] };
  const fresh = { list: [{ id: 1 }], more: true };
  const copy = JSON.parse(JSON.stringify(fresh));
  const result = shareEqual(held, fresh);
  assert.deepEqual(fresh, copy);
  assert.equal(result.list, held.list);
  assert.notEqual(fresh.list, held.list);
});
