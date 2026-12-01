import assert from "node:assert/strict";
import { test } from "node:test";
import { chatsLabel, cleanupButtonLabel, cleanupDoneMessage, formatBytes, savedAutoDeleteMessage } from "./historyModel.ts";

test("sizes under a megabyte are shown in kilobytes, at least one", () => {
  assert.equal(formatBytes(0), "1 KB");
  assert.equal(formatBytes(2048), "2 KB");
  assert.equal(formatBytes(1024 * 1024 - 1), "1024 KB");
});

test("sizes of a megabyte or more are shown with one decimal", () => {
  assert.equal(formatBytes(1024 * 1024 * 2.5), "2.5 MB");
});

test("chat counts are singular only for exactly one", () => {
  assert.equal(chatsLabel(0), "0 chats");
  assert.equal(chatsLabel(1), "1 chat");
  assert.equal(chatsLabel(3), "3 chats");
});

test("the saved message depends on whether chats are deleted automatically", () => {
  assert.equal(savedAutoDeleteMessage(0), "Saved. Every chat is kept.");
  assert.equal(savedAutoDeleteMessage(30), "Saved. Chats not used for 30 days are deleted from now on.");
});

test("the cleanup message reports the number of chats and the size change", () => {
  const result = { chats: [{ id: "a" }], bytesBefore: 3 * 1024 * 1024, bytesAfter: 1024 * 1024 };
  assert.equal(cleanupDoneMessage(result), "Deleted 1 chat. The record went from 3.0 MB to 1.0 MB.");
});

test("the delete button label follows the state of the delete flow", () => {
  assert.equal(cleanupButtonLabel(2, false, false), "Delete 2 chats");
  assert.equal(cleanupButtonLabel(2, true, false), "Yes, delete 2 chats for good");
  assert.equal(cleanupButtonLabel(2, true, true), "Deleting...");
});
