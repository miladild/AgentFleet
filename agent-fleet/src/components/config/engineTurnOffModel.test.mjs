import assert from "node:assert/strict";
import { test } from "node:test";
import { pollStep, readTurnOffReport, TURN_OFF_STILL_RUNNING, turnOffLines } from "./engineTurnOffModel.ts";

const item = (outcome, message = `${outcome} message`) => ({ engine: "junie", outcome, message });
const report = (id, state, items = []) => ({ id, state, items });

test("a save with no turn-off, or an answer in another shape, gives no report", () => {
  assert.equal(readTurnOffReport(undefined), null);
  assert.equal(readTurnOffReport(null), null);
  assert.equal(readTurnOffReport({ id: "1", state: "done", items: [] }), null);
  assert.equal(readTurnOffReport({ id: 1, state: "paused", items: [] }), null);
  assert.equal(readTurnOffReport({ id: 1, state: "done" }), null);
});

test("a report keeps only the lines in the expected shape", () => {
  const read = readTurnOffReport(report(3, "done", [item("turnedOff"), { engine: "x", outcome: "exploded", message: "m" }, "junk"]));
  assert.deepEqual(read, report(3, "done", [item("turnedOff")]));
});

test("a running turn-off shows one line saying so", () => {
  assert.deepEqual(turnOffLines(report(1, "running")), [
    { text: "Turning off the engines this switch left unused...", tone: "muted" },
  ]);
});

test("a finished turn-off shows each engine's sentence, done ones as done and failures as warnings", () => {
  const lines = turnOffLines(
    report(1, "done", [
      item("turnedOff", "Turned off Junie Local on this computer."),
      item("nothing", "Ollama on this computer had nothing loaded."),
      item("skipped", "Did not turn off Magnitude: a plan is running."),
      item("failed", "Could not turn off Junie Local: it could not be reached."),
    ]),
  );
  assert.deepEqual(
    lines.map((line) => line.tone),
    ["ok", "muted", "muted", "warn"],
  );
  assert.equal(lines[0].text, "Turned off Junie Local on this computer.");
});

test("no report shows nothing", () => {
  assert.deepEqual(turnOffLines(null), []);
});

test("the panel keeps asking until its own report is done", () => {
  assert.equal(pollStep(4, report(4, "running")), "wait");
  assert.equal(pollStep(4, report(4, "done")), "done");
});

test("an older report still in the backend means its own has not replaced it yet", () => {
  assert.equal(pollStep(4, report(3, "done")), "wait");
});

test("a newer save's report, or none at all, stops the asking", () => {
  assert.equal(pollStep(4, report(5, "running")), "gone");
  assert.equal(pollStep(4, null), "gone");
});

test("giving up says the backend goes on and where to look", () => {
  assert.match(TURN_OFF_STILL_RUNNING.text, /log/);
});
