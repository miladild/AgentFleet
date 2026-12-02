import assert from "node:assert/strict";
import { test } from "node:test";
import {
  BYTES_PER_GIB,
  BYTES_PER_KIB,
  BYTES_PER_MIB,
  formatDateTime,
  formatTime,
  kindWords,
  planProgressText,
  statusWords,
} from "./textFormat.ts";

test("the byte constants are powers of 1024", () => {
  assert.equal(BYTES_PER_KIB, 1024);
  assert.equal(BYTES_PER_MIB, 1024 * 1024);
  assert.equal(BYTES_PER_GIB, 1024 * 1024 * 1024);
});

test("a plan status replaces only its first hyphen, as the status labels always did", () => {
  assert.equal(statusWords("in-progress"), "in progress");
  assert.equal(statusWords("a-b-c"), "a b-c");
  assert.equal(statusWords("done"), "done");
});

test("an event kind replaces every hyphen", () => {
  assert.equal(kindWords("step-started"), "step started");
  assert.equal(kindWords("a-b-c"), "a b c");
});

test("the time and date helpers match the browser's locale formatting of the same instant", () => {
  const iso = "2026-12-02T10:15:30Z";
  assert.equal(formatTime(iso), new Date(iso).toLocaleTimeString());
  assert.equal(formatDateTime(iso), new Date(iso).toLocaleString());
});

test("the plan progress line reads N of M steps, then the update time", () => {
  const updatedUtc = "2026-12-02T10:15:30Z";
  assert.equal(
    planProgressText({ stepsDone: 2, stepsTotal: 5, updatedUtc }),
    `2 of 5 steps - ${new Date(updatedUtc).toLocaleString()}`,
  );
});
