"use client";

import { useEffect, useRef, type RefObject } from "react";
import { createStore, useStore } from "../shared/store";

// The open overlays, newest last. Only the newest one answers Escape and holds Tab.
const layers: symbol[] = [];
// How many of them are modal (they hold Tab and lie over the page behind a scrim).
const modalCount = createStore(0);

/**
 * Whether a modal sheet, drawer or menu is open. The page behind one is covered, so something that must stay
 * answerable (an approval request) moves out from under it while this is true.
 */
export function useModalOpen(): boolean {
  return useStore(modalCount) > 0;
}

const FOCUSABLE =
  'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), summary, [tabindex]:not([tabindex="-1"])';

/** The elements Tab can reach inside a box, leaving out the hidden ones. */
function focusable(box: HTMLElement): HTMLElement[] {
  return [...box.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((element) => element.getClientRects().length > 0);
}

/**
 * The keyboard behaviour of a sheet, drawer or popover while it is open: Escape closes the newest one, focus goes
 * into it (to a [data-autofocus] element if there is one) and returns to where it was when it closes, and with
 * `trap` Tab stays inside it.
 */
export function useLayer(boxRef: RefObject<HTMLElement | null>, { open, onClose, trap = true }: { open: boolean; onClose: () => void; trap?: boolean }) {
  const closeRef = useRef(onClose);
  useEffect(() => {
    closeRef.current = onClose;
  });

  useEffect(() => {
    if (!open) return;
    const id = Symbol();
    layers.push(id);
    if (trap) modalCount.set((count) => count + 1);
    const before = document.activeElement as HTMLElement | null;
    const box = boxRef.current;
    if (box && !box.contains(document.activeElement)) (box.querySelector<HTMLElement>("[data-autofocus]") ?? box).focus({ preventScroll: true });

    function onKeyDown(event: KeyboardEvent) {
      if (layers[layers.length - 1] !== id || event.defaultPrevented) return;
      if (event.key === "Escape") {
        event.preventDefault();
        closeRef.current();
        return;
      }
      const current = boxRef.current;
      if (event.key !== "Tab" || !trap || !current) return;
      const items = focusable(current);
      const first = items[0];
      const last = items[items.length - 1];
      const active = document.activeElement;
      const outside = !current.contains(active);
      if (items.length === 0) event.preventDefault();
      else if (event.shiftKey && (outside || active === first || active === current)) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && (outside || active === last)) {
        event.preventDefault();
        first.focus();
      }
    }

    document.addEventListener("keydown", onKeyDown);
    return () => {
      document.removeEventListener("keydown", onKeyDown);
      layers.splice(layers.indexOf(id), 1);
      if (trap) modalCount.set((count) => count - 1);
      // Return focus only if closing left it nowhere (or inside the box): a click elsewhere keeps its own focus.
      const active = document.activeElement;
      if (before?.isConnected && (!active || active === document.body || box?.contains(active))) before.focus({ preventScroll: true });
    };
  }, [open, trap, boxRef]);
}
