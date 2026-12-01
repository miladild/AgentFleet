// Run with: npm test (compiles first). The text shown when the backend refuses a plan action.
const test = require("node:test");
const assert = require("node:assert/strict");
const { refusalMessage } = require("../out/planRefusal.js");

const FALLBACK = "Could not reject the plan.";

test("a refused action shows the server's reason when it gives one", () => {
  assert.equal(refusalMessage({ error: "Stop the plan first, then reject it." }, FALLBACK), "Stop the plan first, then reject it.");
  assert.equal(refusalMessage({ error: "This plan is already rejected." }, FALLBACK), "This plan is already rejected.");
});

test("a refused action falls back to the given text when the body has no usable reason", () => {
  assert.equal(refusalMessage(null, FALLBACK), FALLBACK);
  assert.equal(refusalMessage(undefined, FALLBACK), FALLBACK);
  assert.equal(refusalMessage({}, FALLBACK), FALLBACK);
  assert.equal(refusalMessage({ error: "" }, FALLBACK), FALLBACK);
  assert.equal(refusalMessage({ error: "   " }, FALLBACK), FALLBACK);
  assert.equal(refusalMessage({ error: 404 }, FALLBACK), FALLBACK);
  assert.equal(refusalMessage("Stop the plan first.", FALLBACK), FALLBACK);
});
