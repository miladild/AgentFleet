// A type-only import: it is erased at run time, so this file loads on its own under node --test.
import type { LIVE_THEMES } from "./liveTheme";

type Theme = (typeof LIVE_THEMES)[number];

/**
 * The order the looks are listed in the picker: the dark ones, then the light ones, each in the order of the given list
 * (LIVE_THEMES in the app). The keyboard moves through the list in this order, so it must match what is on screen.
 */
export function themeMenuOrder<T extends Theme>(themes: readonly T[]): T[] {
  return [...themes.filter((theme) => theme.tone === "dark"), ...themes.filter((theme) => theme.tone === "light")];
}

/**
 * The row the highlight moves to for a key in the picker's list. The arrows step and wrap round the ends, Home and End
 * jump to the first and last row, and any other key leaves the highlight where it is. current is -1 when nothing is
 * highlighted yet.
 */
export function nextIndex(current: number, key: string, count: number): number {
  if (count <= 0) return -1;
  switch (key) {
    case "ArrowDown":
      return current < 0 || current >= count - 1 ? 0 : current + 1;
    case "ArrowUp":
      return current <= 0 ? count - 1 : current - 1;
    case "Home":
      return 0;
    case "End":
      return count - 1;
    default:
      return current;
  }
}
