import { test } from "node:test";
import assert from "node:assert/strict";
import { inTurns } from "./inTurns.ts";

test("each caller of a shared load waits for a turn of its own", async () => {
  const turns = [];
  const order = [];
  const load = inTurns(async (name) => name, () => new Promise((resolve) => turns.push(resolve)));
  const shared = load("highlighter");
  const callers = ["a", "b"].map((caller) => shared.then((result) => order.push(`${caller}:${result}`)));

  await new Promise((resolve) => setImmediate(resolve));
  assert.equal(turns.length, 2);
  assert.deepEqual(order, []);
  turns[0]();
  await callers[0];
  assert.deepEqual(order, ["a:highlighter"]);
  turns[1]();
  await callers[1];
  assert.deepEqual(order, ["a:highlighter", "b:highlighter"]);
});

test("a failed load reaches the caller", async () => {
  const load = inTurns(async () => {
    throw new Error("no grammar");
  });
  await assert.rejects(async () => await load(), /no grammar/);
});
