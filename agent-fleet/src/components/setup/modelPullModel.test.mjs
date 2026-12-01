import assert from "node:assert/strict";
import { test } from "node:test";
import { findPull, formatGb, pullPercent } from "./modelPullModel.ts";

const GB = 1024 ** 3;

test("sizes are shown in gigabytes with one decimal up to 10 GB, and as whole numbers above", () => {
  assert.equal(formatGb(1.5 * GB), "1.5");
  assert.equal(formatGb(10 * GB), "10.0");
  assert.equal(formatGb(12.4 * GB), "12");
});

test("the percentage is rounded down and is zero while the total is unknown", () => {
  assert.equal(pullPercent({ completed: 1, total: 3 }), 33);
  assert.equal(pullPercent({ completed: 5, total: 0 }), 0);
});

test("the newest matching download is the one found", () => {
  const pulls = [
    { id: "old", model: "llama", url: "http://a" },
    { id: "other", model: "phi", url: "http://a" },
    { id: "new", model: "llama", url: "http://a" },
  ];
  assert.equal(findPull(pulls, "llama", () => true).id, "new");
  assert.equal(findPull(pulls, "llama", (url) => url === "http://b"), undefined);
});
