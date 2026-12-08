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

const { buildLog, buildStepActivity, mergeEvents, nextAfter } = await import("./liveFeedModel.ts");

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

const run = (atUtc, kind, extra = {}) => ({ atUtc, kind, stepId: 1, attempt: 1, tier: null, node: null, detail: "", ...extra });

test("run-log lines keep their keys when the backend trims the oldest entries", () => {
  const log = [
    run("2026-10-05T00:00:01Z", "attempt-started"),
    run("2026-10-05T00:00:02Z", "check-failed"),
    run("2026-10-05T00:00:03Z", "check-passed"),
  ];
  const before = buildLog([], log);
  const after = buildLog([], [...log.slice(1), run("2026-10-05T00:00:04Z", "step-done")]);
  const keyOf = (lines, kind) => lines.find((line) => line.kind === kind).key;
  assert.equal(keyOf(after, "check-failed"), keyOf(before, "check-failed"));
  assert.equal(keyOf(after, "check-passed"), keyOf(before, "check-passed"));
  // The genuinely new line has a key that was not seen before, so it is detected as new.
  const seen = new Set(before.map((line) => line.key));
  assert.deepEqual(after.filter((line) => !seen.has(line.key)).map((line) => line.kind), ["step-done"]);
});

test("run-log entries alike in every keyed part still get distinct keys", () => {
  const same = run("2026-10-05T00:00:01Z", "waiting");
  const keys = buildLog([], [same, { ...same }]).map((line) => line.key);
  assert.equal(new Set(keys).size, 2);
});

test("lines at the same moment keep the order they came in, run log before record", () => {
  const at = "2026-10-05T00:00:01Z";
  const record = [9, 10].map((id) => ({ id, at, step: 1, node: null, kind: "route", text: `r${id}` }));
  const runLog = Array.from({ length: 11 }, (_, index) => run(at, "waiting", { attempt: index }));
  const lines = buildLog(record, runLog);
  assert.deepEqual(lines.slice(0, 11).map((line) => line.kind), Array(11).fill("waiting"));
  assert.deepEqual(lines.slice(11).map((line) => line.text), ["r9", "r10"]);
});

test("step activity counts the times the run started a step over by itself", () => {
  const activity = buildStepActivity([], [
    run("2026-10-05T00:00:01Z", "rung-changed", { rung: 3 }),
    run("2026-10-05T00:00:02Z", "step-retried"),
    run("2026-10-05T00:00:03Z", "attempt-started", { rung: 1, round: 1 }),
  ]);
  assert.equal(activity.get(1).retries, 1);
  assert.equal(activity.get(1).rung, 1);
});