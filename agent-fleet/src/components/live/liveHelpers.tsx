import { useEffect,useMemo,useState } from "react";
import { type LiveNode } from "./useLiveFeed";

// ---------- colours and helpers ----------

// The colours live in live.css (--m1 to --m8) so each theme can pick ones that read well on its own background.

const PALETTE = ["var(--m1)", "var(--m2)", "var(--m3)", "var(--m4)", "var(--m5)", "var(--m6)", "var(--m7)", "var(--m8)"];

/** The function that gives a machine its colour, as returned by `useMachineColors`. */
export type ColorOf = ReturnType<typeof useMachineColors>;

/** Each machine keeps one colour everywhere: its card, its badge on a step and its name in the log. */
export function useMachineColors(nodes: LiveNode[]) {
  return useMemo(() => {
    const map = new Map<string, string>();
    nodes.forEach((node, index) => map.set(node.name, PALETTE[index % PALETTE.length]));
    return (name: string | null | undefined) => {
      if (!name) return "var(--muted)";
      const known = map.get(name);
      if (known) return known;
      let hash = 0;
      for (const char of name) hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
      return PALETTE[hash % PALETTE.length];
    };
  }, [nodes]);
}

/** The mark shown on a step for each of its statuses, so a step's state reads without its colour. */
export const GLYPH: Record<string, string> = { pending: "○", running: "◐", done: "✔", failed: "✖", parked: "⏸" };

// A tier as a strength meter and its name, with what it means on hover.
const TIERS: Record<string, { bars: number; hint: string }> = {
  heavy: { bars: 3, hint: "Heavy: the strongest machine, for hard or risky work" },
  standard: { bars: 2, hint: "Standard: a mid-size model, for ordinary work" },
  light: { bars: 1, hint: "Light: a small, quick model, for small edits" },
};

/** A shared empty list for a step with no siblings or no waiting steps, so each render passes the same value. */
export const NO_SIBLINGS: number[] = [];

/** A model tier as a three-bar strength meter next to its name, with a hover hint saying what the tier is for. */
export function TierMeter({ tier }: { tier: string }) {
  const known = TIERS[tier] ?? { bars: 0, hint: tier };
  return (
    <span className={`tier ${tier}`} title={known.hint}>
      {[1, 2, 3].map((bar) => (
        <i key={bar} className={bar <= known.bars ? "on" : ""} />
      ))}
      {tier}
    </span>
  );
}

/** A timestamp in local time with seconds, as the live log writes it. */
export function hhmmss(ms: number) {
  return new Date(ms).toLocaleTimeString([], { hour12: false });
}

/** A span in milliseconds as m:ss, or h:mm:ss from an hour on; a negative span counts as zero. */
export function duration(ms: number) {
  const total = Math.max(0, Math.floor(ms / 1000));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}` : `${m}:${String(s).padStart(2, "0")}`;
}

/** Whether the system asks for less motion, kept current if the setting changes while the page is open. */
export function useReducedMotion() {
  const [reduced, setReduced] = useState(false);
  useEffect(() => {
    const query = window.matchMedia("(prefers-reduced-motion: reduce)");
    setReduced(query.matches);
    const onChange = () => setReduced(query.matches);
    query.addEventListener("change", onChange);
    return () => query.removeEventListener("change", onChange);
  }, []);
  return reduced;
}
