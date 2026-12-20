import assert from "node:assert/strict";
import { test } from "node:test";
import { registerTsResolver } from "../shared/tsResolver.mjs";

registerTsResolver();
const {
  FIT_LABELS,
  capacityScale,
  fitOf,
  formatGb,
  isWellFormedInventory,
  machineOfNode,
  modelBar,
  orderedModels,
  sameModel,
  sharedScale,
  sizeGb,
} = await import("./machinesModel.ts");

const GIB = 1024 ** 3;

const known = (vramGb, ramGb) => ({ state: "known", source: "ssh", os: "linux", gpus: vramGb ? [{ name: "Card", vramGb }] : [], vramGb, ramGb, reason: null, checkedAtUtc: "2026-12-20T00:00:00Z" });
const unknown = { state: "unknown", source: null, os: null, gpus: [], vramGb: null, ramGb: null, reason: "No SSH workspace.", checkedAtUtc: null };

function machine(overrides = {}) {
  return {
    id: "worker",
    nodes: [{ name: "worker", model: "mid:14b", tier: "standard", vision: false, fallback: false, turnedOff: false }],
    thisComputer: false,
    api: "ollama",
    turnedOff: false,
    reachable: true,
    modelsProblem: null,
    models: [],
    missing: [],
    hardware: known(16, 64),
    ...overrides,
  };
}

test("a model that fits in VRAM with room to spare fits; one that only just fits is tight", () => {
  assert.equal(fitOf(9 * GIB, known(16, 64)), "fits");
  assert.equal(fitOf(15 * GIB, known(16, 64)), "tight");
  assert.equal(fitOf(16 * GIB, known(16, 64)), "tight");
});

test("a model larger than VRAM spills into RAM, and one larger than both is too big", () => {
  assert.equal(fitOf(20 * GIB, known(16, 64)), "spills");
  assert.equal(fitOf(80 * GIB, known(16, 64)), "spills");
  assert.equal(fitOf(81 * GIB, known(16, 64)), "too-big");
});

test("without a graphics card everything runs from RAM; without a reading the fit is unknown", () => {
  assert.equal(fitOf(4 * GIB, known(0, 16)), "spills");
  assert.equal(fitOf(20 * GIB, known(0, 16)), "too-big");
  assert.equal(fitOf(4 * GIB, unknown), "unknown");
  assert.equal(fitOf(4 * GIB, { ...known(16, 64), state: "checking" }), "unknown");
  // Memory size not read: larger than VRAM is all that is known.
  assert.equal(fitOf(20 * GIB, known(16, null)), "spills");
});

test("every fit state has words, so colour is never the only sign", () => {
  for (const state of ["fits", "tight", "spills", "too-big", "unknown"]) assert.ok(FIT_LABELS[state].length > 0);
});

test("a machine's bar runs to VRAM plus RAM, or to its largest model when that is bigger", () => {
  assert.equal(capacityScale(known(16, 64), [9 * GIB]), 80);
  assert.equal(capacityScale(known(8, 16), [30 * GIB]), 30);
  // Unknown hardware: the bars compare the models with each other.
  assert.equal(capacityScale(unknown, [9 * GIB, 18 * GIB]), 18);
  assert.equal(capacityScale(unknown, []), 1);
});

test("a model bar is split at the VRAM line, and a model past the end is cut with a mark", () => {
  const fits = modelBar(8 * GIB, known(16, 64), 80);
  assert.deepEqual(fits, { inVramPct: 10, inRamPct: 0, vramLinePct: 20, ramEndPct: 100, overflow: false });

  const spills = modelBar(24 * GIB, known(16, 64), 80);
  assert.equal(spills.inVramPct, 20);
  assert.equal(spills.inRamPct, 10);
  assert.equal(spills.overflow, false);

  const tooBig = modelBar(30 * GIB, known(8, 16), 30);
  assert.equal(tooBig.inVramPct + tooBig.inRamPct, 100);
  assert.equal(tooBig.overflow, true);

  const blind = modelBar(9 * GIB, unknown, 18);
  assert.deepEqual(blind, { inVramPct: 50, inRamPct: 0, vramLinePct: null, ramEndPct: null, overflow: false });
});

test("the overview puts every machine on one scale so they compare at a glance", () => {
  const view = { checkedAtUtc: "", machines: [machine({ hardware: known(16, 64) }), machine({ id: "b", hardware: known(8, 32) }), machine({ id: "c", hardware: unknown })] };
  assert.equal(sharedScale(view.machines), 80);
  assert.equal(sharedScale([machine({ hardware: unknown })]), 1);
});

test("the models the fleet uses come first, then the rest from largest to smallest", () => {
  const models = [
    { name: "big:70b", sizeBytes: 40 * GIB, usedBy: [] },
    { name: "small:4b", sizeBytes: 2 * GIB, usedBy: [] },
    { name: "mid:14b", sizeBytes: 9 * GIB, usedBy: ["worker"] },
  ];
  assert.deepEqual(orderedModels(models).map((model) => model.name), ["mid:14b", "big:70b", "small:4b"]);
});

test("a config entry name finds the machine it is on, also when it is not the first entry", () => {
  const shared = machine({ nodes: [{ name: "worker" }, { name: "eyes" }] });
  const machines = [machine({ id: "hub", nodes: [{ name: "hub" }] }), shared];
  assert.equal(machineOfNode(machines, "eyes"), shared);
  assert.equal(machineOfNode(machines, "nobody"), null);
  assert.equal(machineOfNode(machines, null), null);
});

test("sizes read as gigabytes with one decimal under 100", () => {
  assert.equal(sizeGb(9 * GIB), 9);
  assert.equal(formatGb(9.04), "9.0 GB");
  assert.equal(formatGb(127.6), "128 GB");
  assert.equal(formatGb(0.4), "0.4 GB");
  assert.equal(formatGb(null), "unknown");
});

test("only an answer with a machines list is taken", () => {
  assert.equal(isWellFormedInventory({ checkedAtUtc: "x", machines: [] }), true);
  assert.equal(isWellFormedInventory({ error: "Could not reach the backend." }), false);
  assert.equal(isWellFormedInventory(null), false);
});

test("a model named without a tag is the one listed as name:latest", () => {
  assert.equal(sameModel("see", "see:latest"), true);
  assert.equal(sameModel("Mid:14B", "mid:14b"), true);
  assert.equal(sameModel("mid:14b", "mid:7b"), false);
});
