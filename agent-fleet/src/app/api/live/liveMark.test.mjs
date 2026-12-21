import assert from "node:assert/strict";
import { test } from "node:test";
import { canAnswerUnchanged, markOf } from "./liveMark.ts";

test("the mark is the same for the same answer text and changes when the text does", () => {
  const answer = JSON.stringify({ plan: { status: "running" }, nodes: [], nextAfter: 4 });
  assert.equal(markOf(answer), markOf(answer));
  assert.match(markOf(answer), /^[0-9a-f]{16}$/);
  assert.notEqual(markOf(answer), markOf(answer.replace("running", "done")));
});

test("the mark alone is answered only when the mark matches, nothing is new and no page is waiting", () => {
  const base = { etag: "abc", mark: "abc", newEvents: 0, more: false };
  assert.equal(canAnswerUnchanged(base), true);
  assert.equal(canAnswerUnchanged({ ...base, etag: "" }), false);
  assert.equal(canAnswerUnchanged({ ...base, etag: "old" }), false);
  assert.equal(canAnswerUnchanged({ ...base, newEvents: 1 }), false);
  assert.equal(canAnswerUnchanged({ ...base, more: true }), false);
});
