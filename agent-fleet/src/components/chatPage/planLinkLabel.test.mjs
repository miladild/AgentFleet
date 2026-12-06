import assert from "node:assert/strict";
import { test } from "node:test";
import { planLinkLabel } from "./sessionModel.ts";

test("a running plan is labelled live", () => {
  assert.equal(planLinkLabel("running"), "◉ live");
});

test("a finished, failed or stopped plan is labelled view, not live", () => {
  for (const status of ["completed", "failed", "stopped", "cancelled", ""]) {
    assert.equal(planLinkLabel(status), "◉ view");
  }
});
