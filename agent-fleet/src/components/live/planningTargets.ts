import type { LiveEvent } from "./useLiveFeed";

// ---------- what the planner looked at ----------

export type TargetKind = "file" | "folder" | "search" | "web" | "blocked" | "decision" | "tool";
export type Target = { key: string; kind: TargetKind; label: string; full: string; count: number; lastId: number; slot: number };

function kindOf(tool: string): TargetKind {
  if (/blocked/i.test(tool)) return "blocked";
  if (/web|fetch|docs|learn|browse|url/i.test(tool)) return "web";
  if (/search|find|grep|glob/i.test(tool)) return "search";
  if (/list|tree|dir|overview/i.test(tool)) return "folder";
  if (/decision/i.test(tool)) return "decision";
  if (/read|open|view|file/i.test(tool)) return "file";
  return "tool";
}

// The last two parts of a path ("server/index.ts"), or the words of a search.
function labelOf(kind: TargetKind, target: string): string {
  if (kind === "file" || kind === "folder") {
    const parts = target.replace(/\\/g, "/").split("/").filter(Boolean);
    const label = parts.slice(-2).join("/");
    return kind === "folder" ? `${parts[parts.length - 1] ?? label}/` : label;
  }
  return target.length > 22 ? `${target.slice(0, 21)}…` : target;
}

// Orbits around the planner: six places on the inner one, ten, then fourteen. A target keeps its place.
export const W = 1000;
export const H = 560;
export const CX = W / 2;
export const CY = H / 2;
export const RINGS = [
  { rx: 210, ry: 108, count: 6, offset: 0 },
  { rx: 330, ry: 176, count: 10, offset: Math.PI / 10 },
  { rx: 420, ry: 236, count: 14, offset: 0 },
];
export const SLOTS = RINGS.flatMap((ring) =>
  Array.from({ length: ring.count }, (_, index) => {
    const angle = ring.offset + (index / ring.count) * Math.PI * 2 - Math.PI / 2;
    return { x: CX + ring.rx * Math.cos(angle), y: CY + ring.ry * Math.sin(angle) };
  }),
);


export function targetsOf(events: LiveEvent[]): { targets: Target[]; total: number } {
  const byKey = new Map<string, Target>();
  let order = 0;
  for (const event of events) {
    if (event.kind !== "tool-call" || !event.tool) continue;
    const kind = kindOf(event.tool);
    const full = event.target ?? event.tool;
    const key = `${kind}:${full.toLowerCase()}`;
    const known = byKey.get(key);
    if (known) {
      known.count += 1;
      known.lastId = event.id;
    } else {
      byKey.set(key, { key, kind, label: labelOf(kind, full), full, count: 1, lastId: event.id, slot: order++ % SLOTS.length });
    }
  }
  // Past thirty, a newer target takes the place of the one that had it.
  const bySlot = new Map<number, Target>();
  for (const target of byKey.values()) {
    const holder = bySlot.get(target.slot);
    if (!holder || holder.lastId < target.lastId) bySlot.set(target.slot, target);
  }
  return { targets: [...bySlot.values()], total: byKey.size };
}

