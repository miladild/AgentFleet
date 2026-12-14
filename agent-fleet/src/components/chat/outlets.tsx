"use client";

import { useCallback, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { createStore, useStore } from "../shared/store";

/*
  The chat is mounted once by the page and moved between layouts, so a layout cannot pass it children. Instead the
  chat leaves named empty boxes (ChatOutlet) and a layout fills them (ChatFill); the filled content stays part of
  the layout's own React tree.
*/

export type OutletName =
  /** On the start screen, between the introduction and the suggestions. */
  | "home-extra"
  /** In the message box, next to the plus button. */
  | "composer-tools"
  /** At the end of the conversation, after the last message. */
  | "thread-tail";

const outlets = createStore<Partial<Record<OutletName, HTMLElement>>>({});

/** An empty box inside the chat that a ChatFill renders into. */
export function ChatOutlet({ name, className }: { name: OutletName; className?: string }) {
  const ref = useCallback(
    (node: HTMLDivElement) => {
      outlets.set((current) => ({ ...current, [name]: node }));
      return () => {
        outlets.set((current) => (current[name] === node ? { ...current, [name]: undefined } : current));
      };
    },
    [name],
  );
  return <div ref={ref} className={className} />;
}

/** Renders its children into the chat's box of that name, while there is one. */
export function ChatFill({ name, children }: { name: OutletName; children: ReactNode }) {
  const node = useStore(outlets)[name];
  return node ? createPortal(children, node) : null;
}

/** The box of a name, for a component that renders somewhere else when there is none. */
export function useChatOutlet(name: OutletName): HTMLElement | null {
  return useStore(outlets)[name] ?? null;
}
