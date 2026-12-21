import assert from "node:assert/strict";
import { test } from "node:test";
import { createFeedbackSlot } from "./feedbackSlot.ts";

test("a thumb is sent under the conversation open when it is pressed", () => {
  let thread = "a";
  const sent = [];
  const slot = createFeedbackSlot(() => thread, (id, body) => sent.push([id, body]));
  slot.onThumbsUp({ id: "m1", content: "hello" });
  thread = "b";
  slot.onThumbsDown({ id: "m2", content: "x".repeat(400) });
  assert.deepEqual(sent[0], ["a", { rating: "up", messageId: "m1", excerpt: "hello" }]);
  assert.equal(sent[1][0], "b");
  assert.equal(sent[1][1].rating, "down");
  assert.equal(sent[1][1].excerpt.length, 300);
});

test("nothing is sent without a conversation, and a message without text has an empty excerpt", () => {
  let thread = null;
  const sent = [];
  const slot = createFeedbackSlot(() => thread, (id, body) => sent.push([id, body]));
  slot.onThumbsUp({ id: "m1", content: "hi" });
  assert.equal(sent.length, 0);
  thread = "t";
  slot.onThumbsUp({ id: "m2", content: [{ type: "image" }] });
  assert.equal(sent[0][1].excerpt, "");
});
