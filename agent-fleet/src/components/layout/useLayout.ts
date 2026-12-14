"use client";

import { useCallback, useSyncExternalStore } from "react";
import { LAYOUT_STORAGE_KEY, parseLayout, type LayoutChoice } from "./layoutModel";

const CHANGED_EVENT = "fleet:layout-changed";

function currentLayout(): LayoutChoice {
  return parseLayout(document.documentElement.getAttribute("data-layout"));
}

function applyLayout(layout: LayoutChoice) {
  document.documentElement.setAttribute("data-layout", layout);
  window.dispatchEvent(new Event(CHANGED_EVENT));
}

function subscribe(onChange: () => void): () => void {
  // Another tab of the web UI changed the choice: follow it here too.
  const onStorage = (event: StorageEvent) => {
    if (event.key === LAYOUT_STORAGE_KEY) applyLayout(parseLayout(event.newValue));
  };
  window.addEventListener("storage", onStorage);
  window.addEventListener(CHANGED_EVENT, onChange);
  return () => {
    window.removeEventListener("storage", onStorage);
    window.removeEventListener(CHANGED_EVENT, onChange);
  };
}

/** The layout to draw, or null while the page is rendered on the server, which cannot know the stored choice. */
export function useLayout(): LayoutChoice | null {
  return useSyncExternalStore(subscribe, currentLayout, () => null);
}

/** The user's layout choice and a setter that applies it at once and keeps it in this browser. */
export function useLayoutChoice(): [LayoutChoice | null, (layout: LayoutChoice) => void] {
  const layout = useLayout();
  const setLayout = useCallback((next: LayoutChoice) => {
    try {
      localStorage.setItem(LAYOUT_STORAGE_KEY, next);
    } catch {
      // Storage can be turned off; the layout still changes for this page.
    }
    applyLayout(next);
  }, []);
  return [layout, setLayout];
}
