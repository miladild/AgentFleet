import assert from "node:assert/strict";
import { test } from "node:test";
import { modelLabPathAllowed } from "./modelLabPaths.ts";

const id = "0123456789abcdef0123456789abcdef";

test("the training environment's update routes are passed on with their methods", () => {
  assert.equal(modelLabPathAllowed(["training", "runtime", "update"], "GET"), true);
  assert.equal(modelLabPathAllowed(["training", "runtime", "check"], "POST"), true);
  assert.equal(modelLabPathAllowed(["training", "runtime", "update"], "POST"), true);
  assert.equal(modelLabPathAllowed(["training", "runtime", "update", "stop"], "POST"), true);
  assert.equal(modelLabPathAllowed(["training", "runtime", "rollback"], "POST"), true);
});

test("a finished model can be added to Ollama again, with the one method for it", () => {
  assert.equal(modelLabPathAllowed(["training", id, "register"], "POST"), true);
  assert.equal(modelLabPathAllowed(["training", id, "register"], "GET"), false);
  assert.equal(modelLabPathAllowed(["training", "other", "register"], "POST"), false);
});

test("the update routes refuse the other methods and paths the proxy does not know", () => {
  assert.equal(modelLabPathAllowed(["training", "runtime", "check"], "GET"), false);
  assert.equal(modelLabPathAllowed(["training", "runtime", "rollback"], "DELETE"), false);
  assert.equal(modelLabPathAllowed(["training", "runtime", "update", "stop", "extra"], "POST"), false);
  assert.equal(modelLabPathAllowed(["training", "runtime", "unknown"], "POST"), false);
  assert.equal(modelLabPathAllowed(["training", id], "GET"), true);
});
