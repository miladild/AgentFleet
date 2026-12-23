import assert from "node:assert/strict";
import { test } from "node:test";
import { canDownloadModel, machineDotClass, machineDotTitle, statusNoteText } from "./machineCardModel.ts";

const HINT = "Could not reach it.";
const status = (overrides) => ({ name: "worker", ready: false, reachable: false, listsModels: false, ...overrides });

test("the status dot is coloured by its tone", () => {
  assert.equal(machineDotClass("ready"), "bg-emerald-400");
  assert.equal(machineDotClass("down"), "bg-red-500");
});

test("the status dot says what the last check found", () => {
  assert.equal(machineDotTitle(undefined, "unknown"), "not checked yet (new or just saved)");
  assert.equal(machineDotTitle(status({ ready: true, reachable: true }), "ready"), "ready to answer");
  assert.equal(machineDotTitle(status({}), "off"), "turned off by its Vision machine setting");
  assert.equal(machineDotTitle(status({}), "down"), "not reachable");
  assert.equal(machineDotTitle(status({ reachable: true, listsModels: true }), "warn"), "model listed, but it did not answer");
  assert.equal(machineDotTitle(status({ reachable: true }), "warn"), "reachable, but the model is not installed there");
});

test("a reachable machine without the model is told to download it", () => {
  assert.equal(
    statusNoteText(status({ reachable: true }), "model-x", HINT),
    "Reachable, but model-x is not downloaded there yet. Download it, or pick an installed model under Edit.",
  );
});

test("a listed model that did not answer gives the reason", () => {
  assert.equal(
    statusNoteText(status({ reachable: true, listsModels: true, reason: "timeout" }), "model-x", HINT),
    "The model is listed, but it did not answer a small test request (timeout). Fleet will check again in a few minutes.",
  );
});

test("an unreachable machine gets the general hint", () => {
  assert.equal(statusNoteText(status({}), "model-x", HINT), HINT);
});

test("a machine that refused the request is told which key it needs, not that its model is missing", () => {
  const refused = status({ reachable: true, reason: "unauthorized" });
  assert.equal(machineDotTitle(refused, "warn"), "reachable, but it refused the request (a key is needed)");
  assert.match(statusNoteText(refused, "model-x", HINT, "junie"), /refused the request.*FLEET_JUNIE_API_KEY/);
  assert.match(statusNoteText(refused, "model-x", HINT, "magnitude"), /refused the request.*FLEET_MAGNITUDE_API_KEY/);
  assert.match(statusNoteText(refused, "model-x", HINT, "strata"), /refused the request.*FLEET_STRATA_API_KEY/);
  assert.doesNotMatch(statusNoteText(refused, "model-x", HINT, "junie"), /downloaded/);
});

test("a Junie Local or Strata model that is not there is picked from its list, not downloaded", () => {
  const missing = status({ reachable: true });
  assert.match(statusNoteText(missing, "model-x", HINT, "junie"), /Junie Local does not serve model-x/);
  assert.match(statusNoteText(missing, "model-x", HINT, "strata"), /Strata does not serve model-x/);
  assert.match(statusNoteText(missing, "model-x", HINT, "magnitude"), /not downloaded there yet/);
});

test("a missing model can be downloaded onto every engine but Junie Local and Strata, and not while the request is refused", () => {
  const missing = status({ reachable: true });
  assert.equal(canDownloadModel(missing, null), true);
  assert.equal(canDownloadModel(missing, "magnitude"), true);
  assert.equal(canDownloadModel(missing, "junie"), false);
  assert.equal(canDownloadModel(missing, "strata"), false);
  assert.equal(canDownloadModel(status({ reachable: true, reason: "unauthorized" }), null), false);
  assert.equal(canDownloadModel(status({ reachable: true, listsModels: true }), null), false);
  assert.equal(canDownloadModel(status({}), null), false);
});
