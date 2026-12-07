import { useSyncExternalStore } from "react";
import { asLiveTheme, DEFAULT_LIVE_THEME, LIVE_THEME_KEY, LIVE_THEMES, type LiveThemeId } from "./liveTheme";

const listeners = new Set<() => void>();

function subscribe(listener: () => void) {
  listeners.add(listener);
  window.addEventListener("storage", listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener("storage", listener);
  };
}

// The attribute on <html> is the one source of truth: the head script sets it before the first paint.
function current(): LiveThemeId {
  return asLiveTheme(document.documentElement.getAttribute("data-live-theme"));
}

function choose(id: LiveThemeId) {
  document.documentElement.setAttribute("data-live-theme", id);
  try {
    localStorage.setItem(LIVE_THEME_KEY, id);
  } catch {
    // Storage can be off (private mode): the choice then lasts until the page closes.
  }
  listeners.forEach((listener) => listener());
}

/** A small picker in the top bar for the look of the live view; the choice is kept in this browser. */
export function LiveThemeSwitch() {
  const theme = useSyncExternalStore(subscribe, current, () => DEFAULT_LIVE_THEME);
  return (
    <label className="mod live-theme" title="Look of the live view">
      <span aria-hidden="true">◐</span>
      <select aria-label="Theme" value={theme} onChange={(event) => choose(asLiveTheme(event.target.value))}>
        {LIVE_THEMES.map((item) => (
          <option key={item.id} value={item.id}>{item.label}</option>
        ))}
      </select>
    </label>
  );
}
