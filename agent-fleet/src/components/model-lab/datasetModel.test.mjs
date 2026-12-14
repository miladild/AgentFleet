import assert from "node:assert/strict";
import { test } from "node:test";
import {
  buildSaveRequest,
  canPreview,
  canSave,
  CHAT_SOURCE_NOTE,
  isKept,
  keptCount,
  nameProblem,
  pageCount,
  pageOf,
  smallSetWarning,
  sourceText,
  toggleChat,
} from "./datasetModel.ts";

const plain = (index) => ({ index, source: "file", chatTitle: null, messages: [], flags: [] });
const flagged = (index) => ({ ...plain(index), flags: ["secret"] });

test("a plain example is kept unless the user removed it", () => {
  assert.equal(isKept(plain(0), { removed: [], included: [] }), true);
  assert.equal(isKept(plain(0), { removed: [0], included: [] }), false);
});

test("a flagged example is left out until the user includes it", () => {
  assert.equal(isKept(flagged(2), { removed: [], included: [] }), false);
  assert.equal(isKept(flagged(2), { removed: [], included: [2] }), true);
  assert.equal(isKept(flagged(2), { removed: [2], included: [2] }), false);
});

test("the kept count follows the review state", () => {
  const examples = [plain(0), plain(1), flagged(2), flagged(3)];
  assert.equal(keptCount(examples, { removed: [], included: [] }), 2);
  assert.equal(keptCount(examples, { removed: [1], included: [3] }), 2);
  assert.equal(keptCount(examples, { removed: [0, 1], included: [2, 3] }), 2);
});

test("a set under 50 examples gets a warning, and a large one does not", () => {
  assert.equal(smallSetWarning(49)?.startsWith("Only 49 examples."), true);
  assert.equal(smallSetWarning(1)?.startsWith("Only 1 example."), true);
  assert.equal(smallSetWarning(50), null);
  assert.equal(smallSetWarning(400), null);
});

test("the name must be 1 to 60 characters once trimmed", () => {
  assert.equal(nameProblem("   "), "Enter a name.");
  assert.equal(nameProblem("  tuned  "), null);
  assert.equal(nameProblem("x".repeat(60)), null);
  assert.match(nameProblem("x".repeat(61)), /longer than 60/);
});

test("a preview needs a file with text or a picked chat", () => {
  assert.equal(canPreview(null, []), false);
  assert.equal(canPreview("  \n", []), false);
  assert.equal(canPreview("{}", []), true);
  assert.equal(canPreview(null, ["c1"]), true);
});

test("a save needs a clean preview, something kept and a valid name", () => {
  const ready = { hasPreview: true, errorCount: 0, kept: 3, name: "runs", saving: false };
  assert.equal(canSave(ready), true);
  assert.equal(canSave({ ...ready, hasPreview: false }), false);
  assert.equal(canSave({ ...ready, errorCount: 1 }), false);
  assert.equal(canSave({ ...ready, kept: 0 }), false);
  assert.equal(canSave({ ...ready, name: "" }), false);
  assert.equal(canSave({ ...ready, saving: true }), false);
});

test("picking and unpicking chats keeps order and never repeats", () => {
  let picked = toggleChat([], "a", true);
  picked = toggleChat(picked, "b", true);
  picked = toggleChat(picked, "a", true);
  assert.deepEqual(picked, ["a", "b"]);
  assert.deepEqual(toggleChat(picked, "a", false), ["b"]);
  assert.deepEqual(toggleChat(picked, "zz", false), ["a", "b"]);
});

test("the review pages clamp to the pages that exist", () => {
  const items = Array.from({ length: 23 }, (_, index) => index);
  assert.equal(pageCount(23), 3);
  assert.equal(pageCount(0), 1);
  assert.deepEqual(pageOf(items, 3).items, [20, 21, 22]);
  assert.equal(pageOf(items, 9).page, 3);
  assert.equal(pageOf(items, 0).page, 1);
  assert.deepEqual(pageOf([], 1).items, []);
});

test("the source of an example says where it came from", () => {
  assert.equal(sourceText({ source: "file", chatTitle: null }), "From the file");
  assert.equal(sourceText({ source: "chat", chatTitle: "Sync" }), 'From chat "Sync"');
  assert.equal(sourceText({ source: "chat", chatTitle: null }), 'From chat "Untitled"');
});

test("a save body lists removed and included examples sorted, with the name trimmed", () => {
  const body = buildSaveRequest({
    name: "  runs ",
    jsonl: "{}",
    chatIds: ["c1"],
    review: { removed: [4, 1, 4], included: [3] },
  });
  assert.deepEqual(body, { name: "runs", jsonl: "{}", chatIds: ["c1"], excluded: [1, 4], includeFlagged: [3] });
});

test("the chat note says that nothing from a chat is used unless picked", () => {
  assert.match(CHAT_SOURCE_NOTE, /Nothing from a chat is used unless you pick it/);
  assert.match(CHAT_SOURCE_NOTE, /hold no prompts or replies/);
});
