import assert from "node:assert/strict";
import { test } from "node:test";
import { DEFAULT_LAYOUT, LAYOUT_CHOICES, LAYOUT_STORAGE_KEY, layoutInitScript, parseLayout } from "./layoutModel.ts";

test("a stored layout is read back, and anything else falls back to the workbench", () => {
  for (const { id } of LAYOUT_CHOICES) assert.equal(parseLayout(id), id);
  assert.equal(DEFAULT_LAYOUT, "workbench");
  for (const value of [null, undefined, "", "Focus", "grid", 1]) assert.equal(parseLayout(value), "workbench");
});

/** Runs the head script against a fake page: a stored value, or a store that throws. */
function runInitScript({ stored, storageThrows = false }) {
  const attributes = new Map();
  const documentElement = { setAttribute: (name, value) => attributes.set(name, value) };
  const localStorage = {
    getItem(key) {
      if (storageThrows) throw new Error("storage is off");
      return key === LAYOUT_STORAGE_KEY ? stored : null;
    },
  };
  new Function("document", "localStorage", layoutInitScript())({ documentElement }, localStorage);
  return attributes.get("data-layout");
}

test("the head script marks the page with the stored layout, or the default", () => {
  assert.equal(runInitScript({ stored: "inbox" }), "inbox");
  assert.equal(runInitScript({ stored: "nonsense" }), "workbench");
  assert.equal(runInitScript({ stored: null }), "workbench");
  assert.equal(runInitScript({ stored: "focus", storageThrows: true }), "workbench");
});
