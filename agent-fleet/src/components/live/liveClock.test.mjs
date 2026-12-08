import assert from "node:assert/strict";
import { test } from "node:test";
import { elapsedMs, nextTickMs } from "./liveClock.ts";

test("the elapsed timer runs to now while the plan runs and stops at the end", () => {
  assert.equal(elapsedMs(null, null, 5_000), null);
  assert.equal(elapsedMs(1_000, null, 5_000), 4_000);
  assert.equal(elapsedMs(1_000, 3_000, 99_000), 2_000);
});

test("the elapsed timer is measured on the server's clock when an offset is known, and is never negative", () => {
  assert.equal(elapsedMs(10_000, null, 5_000, 6_000), 1_000);
  assert.equal(elapsedMs(10_000, null, 5_000), 0);
  assert.equal(elapsedMs(1_000, 3_000, 99_000, 50_000), 2_000);
});

test("the wall clock keeps ticking after the end: every second while running, else at the next minute", () => {
  assert.equal(nextTickMs(true, 12_345), 1000);
  const wait = nextTickMs(false, 60_000 * 7 + 15_000);
  assert.ok(wait > 45_000 && wait <= 45_100, `waited ${wait}`);
  assert.ok(nextTickMs(false, 60_000 * 7) > 0);
});
