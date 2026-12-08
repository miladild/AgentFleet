/** The looks of the live view. Their colours are in live.css, one block per id under html[data-live-theme]. */
export const LIVE_THEMES = [
  { id: "neon", label: "Neon night" },
  { id: "paper", label: "Paper" },
  { id: "dusk", label: "Calm dusk" },
  { id: "contrast", label: "High contrast" },
] as const;

export type LiveThemeId = (typeof LIVE_THEMES)[number]["id"];

export const DEFAULT_LIVE_THEME: LiveThemeId = "neon";

/** The localStorage key the choice is kept under. */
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
