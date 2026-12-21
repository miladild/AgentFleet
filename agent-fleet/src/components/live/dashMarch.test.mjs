import { test } from "node:test";
import assert from "node:assert/strict";
import { DASH_PERIOD, DASH_STEPS, dashOffset } from "./dashMarch.ts";

test("the dashes move one period over the steps and start again", () => {
  assert.equal(dashOffset(0), -0);
  assert.equal(dashOffset(1), -DASH_PERIOD / DASH_STEPS);
  assert.equal(dashOffset(DASH_STEPS - 1), (-DASH_PERIOD * (DASH_STEPS - 1)) / DASH_STEPS);
  assert.equal(dashOffset(DASH_STEPS), dashOffset(0));
});
