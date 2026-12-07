"use client";

import { useCallback, useSyncExternalStore } from "react";
import {
  THEME_CHANGED_EVENT,
  THEME_STORAGE_KEY,
  parseThemeChoice,
  resolveTheme,
  type ResolvedTheme,
  type ThemeChoice,
} from "./themeModel";

const DARK_QUERY = "(prefers-color-scheme: dark)";

function systemPrefersDark(): boolean {
  try {
    return window.matchMedia(DARK_QUERY).matches;
  } catch {
    return true;
  }
}

/** Marks <html> with the theme for a choice, the same way the head script does on load, and tells the page. */
function applyTheme(choice: ThemeChoice) {
  const theme = resolveTheme(choice, systemPrefersDark());
  const root = document.documentElement;
  root.setAttribute("data-theme", theme);
  root.setAttribute("data-theme-choice", choice);
  root.classList.toggle("dark", theme === "dark");
  window.dispatchEvent(new CustomEvent(THEME_CHANGED_EVENT, { detail: theme }));
}

function currentChoice(): ThemeChoice {
  return parseThemeChoice(document.documentElement.getAttribute("data-theme-choice"));
}

function subscribe(onChange: () => void): () => void {
  const media = window.matchMedia(DARK_QUERY);
  // A "system" choice follows the operating system while the page is open.
  const onSystemChange = () => {
    if (currentChoice() === "system") applyTheme("system");
  };
  // Another tab of the web UI changed the choice: follow it here too.
  const onStorage = (event: StorageEvent) => {
    if (event.key === THEME_STORAGE_KEY) applyTheme(parseThemeChoice(event.newValue));
  };
  media.addEventListener("change", onSystemChange);
  window.addEventListener("storage", onStorage);
  window.addEventListener(THEME_CHANGED_EVENT, onChange);
  return () => {
    media.removeEventListener("change", onSystemChange);
    window.removeEventListener("storage", onStorage);
    window.removeEventListener(THEME_CHANGED_EVENT, onChange);
  };
}

const readChoice = () => currentChoice();
const readTheme = (): ResolvedTheme => (document.documentElement.getAttribute("data-theme") === "light" ? "light" : "dark");
// The server draws the page dark; the head script corrects <html> before paint, and React reads the real value after.
const serverChoice = (): ThemeChoice => "dark";
const serverTheme = (): ResolvedTheme => "dark";

/** The theme the page is drawn in right now, updated when the user or the system changes it. */
export function useResolvedTheme(): ResolvedTheme {
  return useSyncExternalStore(subscribe, readTheme, serverTheme);
}

/** The user's theme choice and a setter that applies it at once and keeps it in this browser. */
export function useThemeChoice(): [ThemeChoice, (choice: ThemeChoice) => void] {
  const choice = useSyncExternalStore(subscribe, readChoice, serverChoice);
  const setChoice = useCallback((next: ThemeChoice) => {
    try {
      localStorage.setItem(THEME_STORAGE_KEY, next);
    } catch {
      // Storage can be turned off; the theme still changes for this page.
    }
    applyTheme(next);
  }, []);
  return [choice, setChoice];
}
