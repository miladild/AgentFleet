import assert from "node:assert/strict";
import { test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

// compareModel.ts imports ./modelLabModel without an extension, so the resolver is registered before the import.
registerTsResolver();
const {
  baseOfVariant,
  bothSidesDone,
  comparisonRows,
  failureText,
  passText,
  progressText,
  sameModel,
  sideTotals,
  startProblem,
  warmupText,
} = await import("./compareModel.ts");

const task = (name, runs, passedHidden, extra = {}) => ({
  task: name,
  runs,
  passedHidden,
  planStatus: "done",
  attempts: 2,
  minutes: 1.5,
  failureClass: "",
  ...extra,
});

const side = (model, tasks) => ({
  model,
  tasks,
  totals: {
    runs: tasks.reduce((sum, entry) => sum + entry.runs, 0),
    passedHidden: tasks.reduce((sum, entry) => sum + entry.passedHidden, 0),
    minutes: tasks.reduce((sum, entry) => sum + entry.minutes, 0),
  },
  imported: 0,
  duplicates: 0,
});

test("each task gets one row with both sides, and a task a side did not run shows as not run", () => {
  const rows = comparisonRows({
    tasks: ["lru-cache", "merge-intervals"],
    baselineResult: side("qwen2.5:7b", [task("lru-cache", 3, 1, { failureClass: "hidden tests failed" })]),
    candidateResult: side("lab-tuned", [task("lru-cache", 3, 3), task("merge-intervals", 3, 2)]),
  });

  assert.deepEqual(rows.map((row) => row.task), ["lru-cache", "merge-intervals"]);
  assert.equal(rows[0].baseline.present, true);
  assert.equal(rows[0].baseline.passed, 1);
  assert.equal(rows[1].baseline.present, false);
  assert.equal(passText(rows[1].baseline), "no runs");
  assert.equal(passText(rows[0].candidate), "3 of 3");
  assert.equal(failureText(rows[0].baseline), "hidden tests failed");
  assert.equal(failureText(rows[0].candidate), "none");
  assert.equal(failureText(rows[1].baseline), "-");
});

test("totals come from the side, and are null while a side has no result", () => {
  const result = side("qwen2.5:7b", [task("lru-cache", 3, 2), task("merge-intervals", 2, 0)]);
  assert.deepEqual(sideTotals(result), { runs: 5, passed: 2, minutes: 3 });
  assert.equal(sideTotals(null), null);
});

test("the progress line names the side and counts its runs, and is absent once the comparison ends", () => {
  const running = { status: "running", side: "candidate", completedRuns: 2, runsPerSide: 6 };
  assert.equal(progressText(running), "Running the candidate: 2 of 6 runs done.");
  assert.equal(progressText({ status: "running", side: null, completedRuns: 0, runsPerSide: 6 }), "Starting the comparison...");
  assert.equal(progressText({ ...running, status: "done" }), null);
});

test("a model name matches its tag, and a variant preselects the model it was made from", () => {
  assert.equal(sameModel("qwen2.5:7b", "qwen2.5:7b:latest"), false);
  assert.equal(sameModel("lab-tuned", "lab-tuned:latest"), true);
  const variants = [{ name: "lab-tuned", node: "worker-a", baseModel: "qwen2.5:7b" }];
  assert.equal(baseOfVariant(variants, "worker-a", "lab-tuned:latest"), "qwen2.5:7b");
  assert.equal(baseOfVariant(variants, "worker-b", "lab-tuned"), null);
  assert.equal(baseOfVariant(variants, "worker-a", "phi4:14b"), null);
});

test("a start is refused with the first plain reason", () => {
  const ready = { sourceSet: true, running: false, node: "worker-a", baseline: "qwen2.5:7b", candidate: "lab-tuned", tasks: ["lru-cache"], repeat: 3 };
  assert.equal(startProblem(ready), null);
  assert.equal(startProblem({ ...ready, sourceSet: false }), "Set the Fleet source folder first.");
  assert.equal(startProblem({ ...ready, running: true }), "A comparison is already running. Wait for it or stop it.");
  assert.equal(startProblem({ ...ready, candidate: "qwen2.5:7b" }), "Pick two different models.");
  assert.equal(startProblem({ ...ready, tasks: [] }), "Choose at least one task.");
  assert.equal(startProblem({ ...ready, repeat: 6 }), "Repeat must be from 1 to 5.");
});

test("a comparison has both sides done only when both have results", () => {
  const base = { baselineResult: side("a", []), candidateResult: null };
  assert.equal(bothSidesDone(base), false);
  assert.equal(bothSidesDone({ baselineResult: side("a", []), candidateResult: side("b", []) }), true);
});

test("startProblem gives the busy reason before any other problem, and lets a free lab start", () => {
  const base = { sourceSet: true, running: false, node: "worker-a", baseline: "a", candidate: "b", tasks: ["lru-cache"], repeat: 1 };
  assert.equal(startProblem({ ...base, busyReason: "A plan is running." }), "A plan is running.");
  assert.equal(startProblem({ ...base, busyReason: null }), null);
  assert.equal(startProblem({ ...base, sourceSet: false, busyReason: "A plan is running." }), "Set the Fleet source folder first.");
});

test("warm-up text names each side that has a number and is null when neither does", () => {
  assert.equal(warmupText({ baseline: 12, candidate: 8 }), "Warm-up: baseline 12 s, candidate 8 s");
  assert.equal(warmupText({ baseline: 75, candidate: null }), "Warm-up: baseline 1 min 15 s");
  assert.equal(warmupText({ baseline: null, candidate: null }), null);
  assert.equal(warmupText(null), null);
  assert.equal(warmupText(undefined), null);
});
