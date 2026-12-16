import assert from "node:assert/strict";
import { test } from "node:test";
import {
  canRollBack,
  canStartUpdate,
  checkText,
  environmentText,
  isUpdateRunning,
  updateHeadline,
  updateLabel,
  updateStageText,
  updateTone,
} from "./runtimeModel.ts";

const ready = {
  state: "ready",
  unslothVersion: "2026.12.9",
  unslothZooVersion: "2026.12.7",
  llamaCppTag: "b13258",
  previousVersion: "2026.11.1",
  defaults: null,
};
const check = {
  installed: { unslothVersion: "2026.12.9", unslothZooVersion: "2026.12.7" },
  available: { unsloth: "2026.12.10", unslothZoo: "2026.12.8" },
  updateAvailable: true,
};

test("the environment line names the versions in use, or says why they cannot be shown", () => {
  assert.equal(environmentText(ready), "In use: unsloth 2026.12.9, unsloth_zoo 2026.12.7.");
  assert.equal(environmentText({ ...ready, unslothZooVersion: null }), "In use: unsloth 2026.12.9.");
  assert.equal(environmentText({ ...ready, unslothVersion: null, unslothZooVersion: null }), "In use. Its versions are not recorded.");
  assert.equal(environmentText({ ...ready, state: "missing" }), "Not set up yet. Run the setup script first.");
  assert.equal(environmentText({ ...ready, state: "broken" }), "Broken: its Python cannot run. Run the setup script again.");
  assert.equal(environmentText(null), "WSL did not answer, so the training environment could not be read.");
  assert.equal(environmentText(undefined), "Checking the training environment...");
});

test("a check says what the newest releases are, and whether it is already the one in use", () => {
  assert.equal(checkText(check), "Newest on PyPI: unsloth 2026.12.10, unsloth_zoo 2026.12.8.");
  assert.equal(
    checkText({ ...check, updateAvailable: false }),
    "Newest on PyPI: unsloth 2026.12.10, unsloth_zoo 2026.12.8. This is already the one in use.",
  );
  assert.equal(updateLabel(check), "Update to 2026.12.10");
});

test("an update can start only after a check found a newer release, with nothing blocking it", () => {
  assert.equal(canStartUpdate(check, null, false), true);
  assert.equal(canStartUpdate(null, null, false), false);
  assert.equal(canStartUpdate({ ...check, updateAvailable: false }, null, false), false);
  assert.equal(canStartUpdate(check, "A training job is running.", false), false);
  assert.equal(canStartUpdate(check, null, true), false);
});

test("a rollback needs an earlier environment in use and nothing blocking it", () => {
  assert.equal(canRollBack(ready, null, false), true);
  assert.equal(canRollBack({ ...ready, previousVersion: null }, null, false), false);
  assert.equal(canRollBack({ ...ready, state: "broken" }, null, false), false);
  assert.equal(canRollBack(ready, "A plan is running or approved.", false), false);
  assert.equal(canRollBack(ready, null, true), false);
  assert.equal(canRollBack(undefined, null, false), false);
});

test("the stages and the status of an update read in plain words", () => {
  assert.equal(updateStageText("installing"), "Building the new environment");
  assert.equal(updateStageText("testing"), "Testing it on a small model");
  assert.equal(updateStageText("switching"), "Switching to it");
  assert.equal(isUpdateRunning({ status: "running" }), true);
  assert.equal(isUpdateRunning({ status: "failed" }), false);
  assert.equal(isUpdateRunning(null), false);
  assert.equal(updateTone("done"), "green");
  assert.equal(updateTone("failed"), "red");
  assert.equal(updateTone("running"), "amber");
  assert.equal(updateTone("stopped"), "plain");
});

test("the headline of an update says what it is doing or how it ended, and that a failure left the environment in use alone", () => {
  const base = { stage: "testing", unslothVersion: "2026.12.10" };
  assert.equal(updateHeadline({ ...base, status: "running" }), "Testing it on a small model, for unsloth 2026.12.10.");
  assert.equal(updateHeadline({ ...base, status: "done" }), "Now using unsloth 2026.12.10. The earlier environment is kept for a rollback.");
  assert.match(updateHeadline({ ...base, status: "failed" }), /environment in use was not changed/);
  assert.match(updateHeadline({ ...base, status: "stopped" }), /environment in use was not changed/);
  assert.match(updateHeadline({ ...base, status: "interrupted" }), /restart/);
});
