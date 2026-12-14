"use client";

import { useCallback } from "react";
import { createPortal } from "react-dom";
import { createStore, useStore } from "../shared/store";
import { cx } from "../ui/cx";
import { FleetChat } from "./FleetChat";

// The one box the chat lives in. It is moved from slot to slot, never remounted: a second chat would start a new
// thread and drop the conversation on screen, the draft and the attachments.
let host: HTMLDivElement | null = null;
const placed = createStore(false);

function hostNode(): HTMLDivElement {
  if (!host) {
    host = document.createElement("div");
    host.className = "fleet-chat-host";
  }
  return host;
}

/** Where a layout puts the chat. Exactly one is on screen at a time. */
export function ChatSlot({ className }: { className?: string }) {
  const ref = useCallback((slot: HTMLDivElement | null) => {
    if (!slot) return;
    slot.appendChild(hostNode());
    placed.set(true);
  }, []);
  return <div ref={ref} className={cx("fleet-chat-slot", className)} />;
}

/** Mounts the chat, once, after the first slot has appeared. */
export function ChatHost() {
  return useStore(placed) ? createPortal(<FleetChat />, hostNode()) : null;
}
