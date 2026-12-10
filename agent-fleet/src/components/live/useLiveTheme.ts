import { useSyncExternalStore } from "react";
import { asLiveTheme, DEFAULT_LIVE_THEME, LIVE_THEME_KEY, themeFromStorage, type LiveThemeId } from "./liveTheme";

const listeners = new Set<() => void>();

/**
 * Another tab picked a theme: put the stored value on this page's <html>, the one source of truth, then tell the pickers.
 * Re-reading the attribute alone would never see the change. A cleared store (key null) falls back to the default.
 */
function onStorage(event: StorageEvent) {
  const theme = themeFromStorage(event.key, event.newValue);
  if (theme === null) return;
  document.documentElement.setAttribute("data-live-theme", theme);
  listeners.forEach((listener) => listener());
}

function subscribe(listener: () => void) {
  if (listeners.size === 0) window.addEventListener("storage", onStorage);
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) window.removeEventListener("storage", onStorage);
  };
}

/**
 * The live view's head script sets the attribute before the first paint. The chat page has no such script, so there
 * the attribute is missing until a choice is made: read the stored value then.
 */
function current(): LiveThemeId {
  const attribute = document.documentElement.getAttribute("data-live-theme");
  if (attribute !== null) return asLiveTheme(attribute);
  try {
    return asLiveTheme(localStorage.getItem(LIVE_THEME_KEY));
  } catch {
    return DEFAULT_LIVE_THEME;
  }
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

/**
 * The live view's theme and a setter that applies it at once and keeps it in this browser. Used by the picker in the
 * live view's bar and by the Appearance tab of the chat's Config panel; an open live view in another tab follows.
 */
export function useLiveTheme(): [LiveThemeId, (id: LiveThemeId) => void] {
  const theme = useSyncExternalStore(subscribe, current, () => DEFAULT_LIVE_THEME);
  return [theme, choose];
}
