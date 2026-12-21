import { test } from "node:test";
import assert from "node:assert/strict";
import { createChatSelection } from "./chatSelection.ts";

test("only the last picked chat is shown", () => {
  const selection = createChatSelection();
  selection.pick("a");
  selection.pick("b");
  assert.equal(selection.settle("a"), false);
  assert.equal(selection.opening, "b");
  assert.equal(selection.settle("b"), true);
  assert.equal(selection.opening, null);
});

test("a chat deleted while it is opening is not shown when it arrives", () => {
  const selection = createChatSelection();
  selection.pick("a");
  assert.equal(selection.remove("a"), true);
  assert.equal(selection.opening, null);
  assert.equal(selection.settle("a"), false);
});

test("deleting another chat leaves the one being opened alone", () => {
  const selection = createChatSelection();
  selection.pick("a");
  assert.equal(selection.remove("b"), false);
  assert.equal(selection.settle("a"), true);
});

test("a resume nothing overtook is applied, also when another chat is deleted", () => {
  const selection = createChatSelection();
  const wanted = selection.resume("last");
  selection.remove("other");
  assert.equal(wanted(), true);
});

test("a resume is dropped once a chat is picked, even after that chat has arrived", () => {
  const selection = createChatSelection();
  const wanted = selection.resume("last");
  selection.pick("a");
  assert.equal(wanted(), false);
  selection.settle("a");
  assert.equal(wanted(), false);
});

test("a resume is dropped once a new chat is started", () => {
  const selection = createChatSelection();
  const wanted = selection.resume("last");
  selection.pick(null);
  assert.equal(wanted(), false);
});

test("a deleted chat is not resumed, until the delete is undone", () => {
  const selection = createChatSelection();
  selection.remove("last");
  const wanted = selection.resume("last");
  assert.equal(wanted(), false);
  selection.restore("last");
  assert.equal(wanted(), true);
});
