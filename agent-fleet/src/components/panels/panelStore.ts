"use client";

import { useCallback } from "react";
import { createStore, useStore } from "../shared/store";

/*
  Which panels are open. A panel's button can sit anywhere (a side pane, a status line, a command menu): it calls
  openPanel, and the panel itself is mounted once by the page (PanelHost). Panels stack in the order they were
  opened, so one opened from another, such as a plan's context from the plans list, lies on top.
*/

export type PanelKind = "config" | "plans" | "context" | "help" | "logs" | "machines";

export type PanelArgs = {
  /** The plan the plans panel shows in full; without one it shows the list. */
  planId?: string | null;
  /** The config entry whose machine the machines panel brings into view. */
  machine?: string | null;
  /** The model the machines panel marks on that machine. */
  model?: string | null;
};

type OpenPanel = { kind: PanelKind } & PanelArgs;

const stack = createStore<OpenPanel[]>([]);

/** Opens a panel on top, or brings it to the top with the new arguments. */
export function openPanel(kind: PanelKind, args: PanelArgs = {}) {
  stack.set((current) => [...current.filter((panel) => panel.kind !== kind), { kind, ...args }]);
}

export function closePanel(kind: PanelKind) {
  stack.set((current) => (current.some((panel) => panel.kind === kind) ? current.filter((panel) => panel.kind !== kind) : current));
}

/** One panel's state: whether it is open, what it was opened with, and the z-index that keeps the stack in order. */
export function usePanel(kind: PanelKind) {
  const panels = useStore(stack);
  const index = panels.findIndex((panel) => panel.kind === kind);
  const setOpen = useCallback((open: boolean) => (open ? openPanel(kind) : closePanel(kind)), [kind]);
  const close = useCallback(() => closePanel(kind), [kind]);
  return {
    open: index >= 0,
    planId: panels[index]?.planId ?? null,
    machine: panels[index]?.machine ?? null,
    model: panels[index]?.model ?? null,
    zIndex: 50 + Math.max(index, 0) * 2,
    setOpen,
    close,
  };
}
