import assert from "node:assert/strict";
import { register } from "node:module";
import { fileURLToPath } from "node:url";
import { test } from "node:test";

// liveFeedModel.ts imports "@/wire/plan" and "./why" without an extension. This resolver maps the alias to src and adds
// the .ts extension, which Node does not do for .ts files.
const srcRoot = fileURLToPath(new URL("../../", import.meta.url));
const resolverSource = `
import { join } from "node:path";
import { pathToFileURL } from "node:url";
const srcRoot = ${JSON.stringify(srcRoot)};
export async function resolve(specifier, context, nextResolve) {
  if (specifier.startsWith("@/")) {
    return nextResolve(pathToFileURL(join(srcRoot, specifier.slice(2) + ".ts")).href, context);
  }
  try {
    return await nextResolve(specifier, context);
  } catch (error) {
    if (error.code === "ERR_MODULE_NOT_FOUND" && specifier.startsWith("./") && !specifier.endsWith(".ts")) {
      return nextResolve(specifier + ".ts", context);
    }
    throw error;
  }
}`;
register(`data:text/javascript,${encodeURIComponent(resolverSource)}`, import.meta.url);

const { mergeEvents, nextAfter } = await import("./liveFeedModel.ts");

const event = (id) => ({ id, at: "2026-10-05T00:00:00Z", step: null, node: null, kind: "route", text: `e${id}` });
const ids = (events) => events.map((item) => item.id);

test("mergeEvents appends the fresh events that are not held yet, in the order received", () => {
  assert.deepEqual(ids(mergeEvents([event(1), event(2)], [event(2), event(3)], 10)), [1, 2, 3]);
});

test("mergeEvents keeps only the newest events up to the cap", () => {
  assert.deepEqual(ids(mergeEvents([event(1), event(2)], [event(3), event(4)], 3)), [2, 3, 4]);
});

test("mergeEvents returns the held events unchanged when nothing is fresh", () => {
  assert.deepEqual(ids(mergeEvents([event(1), event(2)], [], 800)), [1, 2]);
});

test("nextAfter is the newest id of the fresh events, and never goes back", () => {
  assert.equal(nextAfter(0, [event(5), event(7)]), 7);
  assert.equal(nextAfter(9, [event(5)]), 9);
  assert.equal(nextAfter(4, []), 4);
});
