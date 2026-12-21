import { test } from "node:test";
import assert from "node:assert/strict";
import { afterPaint } from "./afterPaint.ts";

test("resolves where there are no animation frames", async () => {
  const started = Date.now();
  await afterPaint();
  assert.ok(Date.now() - started >= 90);
});
