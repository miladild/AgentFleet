import assert from "node:assert/strict";
import { test } from "node:test";
import { isRecord, strings } from "./guards.ts";

test("a record is a plain object, not null and not a list", () => {
  assert.equal(isRecord({}), true);
  assert.equal(isRecord({ a: 1 }), true);
  assert.equal(isRecord(null), false);
  assert.equal(isRecord([]), false);
  assert.equal(isRecord("text"), false);
  assert.equal(isRecord(3), false);
  assert.equal(isRecord(undefined), false);
});

test("strings keeps only the text items of a list", () => {
  assert.deepEqual(strings(["a", 1, "b", null, "c"]), ["a", "b", "c"]);
});

test("strings gives an empty list for anything that is not a list", () => {
  assert.deepEqual(strings("abc"), []);
  assert.deepEqual(strings({ 0: "a" }), []);
  assert.deepEqual(strings(undefined), []);
});
