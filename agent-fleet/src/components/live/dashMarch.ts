/** How the dashes of a busy connector march: one dash period (6 + 8) per second, in seven steps. */
export const DASH_PERIOD = 14;
export const DASH_STEPS = 7;
export const DASH_STEP_MS = Math.round(1000 / DASH_STEPS);

/** The stroke-dashoffset of the given tick. */
export function dashOffset(tick: number): number {
  return (tick % DASH_STEPS) * (-DASH_PERIOD / DASH_STEPS);
}
