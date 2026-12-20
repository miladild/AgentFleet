// The rules of the machines view, as pure functions so the unit tests can pin them: whether a model fits a machine, how its
// bar is drawn, and the order things are listed in.

import type { InstalledModel, Machine, MachineHardware, MachineInventory } from "@/wire/machines";

const BYTES_PER_GIB = 1024 ** 3;

/**
 * Where a model's weights go on a machine. "fits": in graphics memory with room left for the context; "tight": in graphics
 * memory but with little room left, so a long context may push part of it out; "spills": larger than graphics memory, so
 * part runs from RAM on the processor (slower); "too-big": larger than graphics and main memory together; "unknown": the
 * machine's hardware was not read.
 */
export type FitState = "fits" | "tight" | "spills" | "too-big" | "unknown";

/** Above this share of graphics memory a model counts as tight: the context cache needs room beside the weights. */
const TIGHT_SHARE = 0.85;

/** The words for each fit state, shown beside the colour so the state never rests on colour alone. */
export const FIT_LABELS: Record<FitState, string> = {
  fits: "Fits in VRAM",
  tight: "Tight in VRAM",
  spills: "Spills into RAM",
  "too-big": "Too big",
  unknown: "Fit unknown",
};

/** One sentence per fit state, for the legend and the screen reader. */
export const FIT_HINTS: Record<FitState, string> = {
  fits: "The model file fits in graphics memory with room for the context.",
  tight: "The model file fits in graphics memory, but a long context may push part of it into RAM.",
  spills: "Part of the model runs from main memory on the processor, which is several times slower.",
  "too-big": "The model file is larger than graphics and main memory together.",
  unknown: "This machine's graphics card and memory were not read.",
};

/** A size in bytes as gibibytes. */
export function sizeGb(bytes: number): number {
  return bytes / BYTES_PER_GIB;
}

/** "9.0 GB" under 100, "128 GB" from 100 on, "unknown" for a missing value. */
export function formatGb(gb: number | null | undefined): string {
  if (gb === null || gb === undefined || !Number.isFinite(gb)) return "unknown";
  return gb >= 100 ? `${Math.round(gb)} GB` : `${gb.toFixed(1)} GB`;
}

/** Where a model of this size goes on a machine with this hardware. The file size is the floor: the context needs more. */
export function fitOf(sizeBytes: number, hardware: MachineHardware): FitState {
  if (hardware.state !== "known" || hardware.vramGb === null) return "unknown";
  const size = sizeGb(sizeBytes);
  const vram = hardware.vramGb;
  if (vram > 0 && size <= vram) return size <= vram * TIGHT_SHARE ? "fits" : "tight";
  if (hardware.ramGb === null) return "spills";
  return size <= vram + hardware.ramGb ? "spills" : "too-big";
}

/** VRAM plus RAM of a known reading, or null. */
function capacityGb(hardware: MachineHardware): number | null {
  if (hardware.state !== "known" || hardware.vramGb === null) return null;
  return hardware.vramGb + (hardware.ramGb ?? 0);
}

/**
 * The gigabytes the full width of a machine's model bars stands for: VRAM plus RAM, or the largest model when that is larger
 * (so a too-big model still shows where it ends). With unknown hardware the bars compare the models with each other.
 */
export function capacityScale(hardware: MachineHardware, sizesBytes: number[]): number {
  const largest = Math.max(0, ...sizesBytes.map(sizeGb));
  const capacity = capacityGb(hardware);
  const scale = Math.max(capacity ?? 0, largest);
  return scale > 0 ? scale : 1;
}

/** The scale of the overview: the largest VRAM plus RAM of any machine, so every machine's bar is drawn to the same scale. */
export function sharedScale(machines: Machine[]): number {
  const largest = Math.max(0, ...machines.map((machine) => capacityGb(machine.hardware) ?? 0));
  return largest > 0 ? largest : 1;
}

/** How one model's bar is drawn, in percent of its track. */
export type ModelBar = {
  /** The part of the model that sits in graphics memory. */
  inVramPct: number;
  /** The part past graphics memory (in RAM, or past RAM too when it overflows). */
  inRamPct: number;
  /** Where the VRAM line sits on the track; null with unknown hardware. */
  vramLinePct: number | null;
  /** Where VRAM plus RAM ends on the track; null with unknown hardware. */
  ramEndPct: number | null;
  /** The model is larger than VRAM plus RAM. */
  overflow: boolean;
};

const pct = (part: number, whole: number) => Math.round((part / whole) * 10000) / 100;

/** The bar of a model of this size on a machine, drawn on a track of `scaleGb`. */
export function modelBar(sizeBytes: number, hardware: MachineHardware, scaleGb: number): ModelBar {
  const size = sizeGb(sizeBytes);
  const capacity = capacityGb(hardware);
  if (capacity === null || hardware.vramGb === null) {
    return { inVramPct: Math.min(100, pct(size, scaleGb)), inRamPct: 0, vramLinePct: null, ramEndPct: null, overflow: false };
  }
  const vram = hardware.vramGb;
  const inVramPct = Math.min(100, pct(Math.min(size, vram), scaleGb));
  const inRamPct = Math.min(100 - inVramPct, pct(Math.max(0, size - vram), scaleGb));
  return {
    inVramPct,
    inRamPct,
    vramLinePct: Math.min(100, pct(vram, scaleGb)),
    ramEndPct: Math.min(100, pct(capacity, scaleGb)),
    overflow: hardware.ramGb !== null && size > capacity,
  };
}

/** The models the fleet uses first, then the rest from largest to smallest. */
export function orderedModels<T extends Pick<InstalledModel, "name" | "sizeBytes" | "usedBy">>(models: T[]): T[] {
  return [...models].sort((a, b) => {
    const used = Number(b.usedBy.length > 0) - Number(a.usedBy.length > 0);
    return used !== 0 ? used : b.sizeBytes - a.sizeBytes || a.name.localeCompare(b.name);
  });
}

/** The machine a config entry is on, or null. */
export function machineOfNode<T extends Pick<Machine, "nodes">>(machines: T[], node: string | null | undefined): T | null {
  if (!node) return null;
  return machines.find((machine) => machine.nodes.some((entry) => entry.name === node)) ?? null;
}

/** True for an answer that has a machines list; an error body is not one. */
export function isWellFormedInventory(raw: unknown): raw is MachineInventory {
  return typeof raw === "object" && raw !== null && Array.isArray((raw as { machines?: unknown }).machines);
}

/** A stable id for a machine's card, for links and focus. */
export function machineDomId(machine: Pick<Machine, "id">): string {
  return `machine-${machine.id}`;
}

/** The words for how a machine's hardware was read, or why not. */
export function hardwareSourceText(hardware: MachineHardware): string {
  if (hardware.state === "checking") return "Reading the graphics card and memory...";
  if (hardware.state === "known") return hardware.source === "this-computer" ? "Read on this computer" : "Read over SSH";
  return hardware.reason ?? "Not read.";
}

/** Ollama lists "name:tag"; a name without a tag means "latest", as the backend compares them. */
export function sameModel(a: string, b: string): boolean {
  const tagged = (name: string) => (name.includes(":") ? name : `${name}:latest`).toLowerCase();
  return tagged(a.trim()) === tagged(b.trim());
}
