/**
 * The looks of the live view. The default look (neon) is the first block of live.css; paper, dusk and contrast are
 * blocks at its end; the newer looks each have a file of their own under themes/, one block per id under
 * html[data-live-theme]. swatch: four colours that stand for the look in a picker (background, then three accents).
 */
export const LIVE_THEMES = [
  { id: "neon", label: "Neon night", tone: "dark", hint: "Dark, with neon glows and a faint CRT", swatch: ["#0b0c12", "#7dcfff", "#bb9af7", "#00ff99"] },
  { id: "paper", label: "Paper", tone: "light", hint: "Light warm paper, for daylight and printing", swatch: ["#f4efe3", "#1d4fb8", "#a81c3a", "#1b6a2a"] },
  { id: "dusk", label: "Calm dusk", tone: "dark", hint: "Soft muted dark, no neon", swatch: ["#262b36", "#8fb0e0", "#e3b08a", "#a9cc92"] },
  { id: "contrast", label: "High contrast", tone: "dark", hint: "Black and white with bright hues, for projectors", swatch: ["#000000", "#ffe14d", "#4de2ff", "#6dff8a"] },
  { id: "terminal", label: "Phosphor terminal", tone: "dark", hint: "Green phosphor on black, square corners, scan lines", swatch: ["#020a04", "#39ff6a", "#c8ff39", "#5ad1ff"] },
  { id: "nord", label: "Nord frost", tone: "light", hint: "Cool arctic light greys and blues", swatch: ["#eceff4", "#3b6ea5", "#b4572c", "#3f7a3a"] },
  { id: "solar", label: "Solar ember", tone: "dark", hint: "Warm amber and ember on deep brown", swatch: ["#140d06", "#ffa53d", "#ff6a3d", "#c6e36a"] },
  { id: "blueprint", label: "Blueprint", tone: "dark", hint: "White lines on drafting blue, a technical drawing", swatch: ["#0d3b78", "#ffffff", "#ffe27a", "#9ff2c2"] },
  { id: "sakura", label: "Sakura", tone: "light", hint: "Soft blossom pink, rounded and airy", swatch: ["#fbf1f3", "#b8336a", "#4f6f9a", "#3d7a4f"] },
  { id: "graphite", label: "Graphite", tone: "dark", hint: "Flat grey, sharp edges, one signal orange", swatch: ["#1c1d1f", "#ff6b1a", "#d9dadc", "#8fd18a"] },
] as const;

export type LiveThemeId = (typeof LIVE_THEMES)[number]["id"];

export const DEFAULT_LIVE_THEME: LiveThemeId = "neon";

/** The localStorage key the choice is kept under. The live view and the chat's Config panel share it. */
export const LIVE_THEME_KEY = "fleet-live-theme";

/** Whether a stored value is a theme this build knows; anything else falls back to the default. */
export function asLiveTheme(value: string | null | undefined): LiveThemeId {
  return LIVE_THEMES.some((theme) => theme.id === value) ? (value as LiveThemeId) : DEFAULT_LIVE_THEME;
}

/**
 * The theme a storage event from another tab asks for, or null when the event is about another key. A cleared store
 * (key null, as from localStorage.clear()) means the default.
 */
export function themeFromStorage(key: string | null, newValue: string | null): LiveThemeId | null {
  if (key === null) return DEFAULT_LIVE_THEME;
  return key === LIVE_THEME_KEY ? asLiveTheme(newValue) : null;
}

/**
 * A script for the document head that sets the theme attribute before the first paint, so a saved choice shows with no
 * flash of the default. It is inline because it must run before React does.
 */
export const LIVE_THEME_SCRIPT = `try{var t=localStorage.getItem(${JSON.stringify(LIVE_THEME_KEY)});if(t&&${JSON.stringify(LIVE_THEMES.map((theme) => theme.id))}.indexOf(t)>=0)document.documentElement.setAttribute("data-live-theme",t)}catch(e){}`;
