import type { LiveEvent } from "./useLiveFeed";

// ---------- what the model that writes the plan looked at ----------

/** What a tool call looked at: a file, a folder, a search, the web, a blocked call, a decision, or another tool. */
export type TargetKind = "file" | "folder" | "search" | "web" | "blocked" | "decision" | "tool";
/** One thing the planning model looked at, counted across its calls and given a place on the scan map. */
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

/** Width of the scan map's drawing area. */
export const W = 1000;
/** Height of the scan map's drawing area. */
export const H = 560;
/** Horizontal centre of the scan map, where the model that writes the plan is drawn. */
export const CX = W / 2;
/** Vertical centre of the scan map, where the model that writes the plan is drawn. */
export const CY = H / 2;
/**
 * The three orbits around the centre: six places on the inner one, ten on the next and fourteen on the outer. Each ring
 * has its radii and the angle its first place starts at.
 */
export const RINGS = [
  { rx: 210, ry: 108, count: 6, offset: 0 },
  { rx: 330, ry: 176, count: 10, offset: Math.PI / 10 },
  { rx: 420, ry: 236, count: 14, offset: 0 },
];
/** Every place on the rings as a point on the map, inner ring first; a target keeps the place it was given. */
export const SLOTS = RINGS.flatMap((ring) =>
  Array.from({ length: ring.count }, (_, index) => {
    const angle = ring.offset + (index / ring.count) * Math.PI * 2 - Math.PI / 2;
    return { x: CX + ring.rx * Math.cos(angle), y: CY + ring.ry * Math.sin(angle) };
  }),
);


/**
 * Groups the tool calls of a feed by what they looked at and counts them. Returns one target per place on the map (the
 * newest holder of a place wins once there are more targets than places) and the number of distinct targets.
 */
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

