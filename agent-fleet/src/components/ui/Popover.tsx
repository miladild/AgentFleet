"use client";

import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode, type RefObject } from "react";
import { createPortal } from "react-dom";
import { cx } from "./cx";
import { useLayer } from "./useLayer";

const GAP = 6;
const EDGE = 8;

/** Where the popover goes: under its anchor, or above it when there is clearly more room there. */
function place(anchor: DOMRect, width: number, height: number): CSSProperties {
  const left = Math.max(EDGE, Math.min(anchor.left, window.innerWidth - width - EDGE));
  const below = window.innerHeight - anchor.bottom - GAP - EDGE;
  const above = anchor.top - GAP - EDGE;
  return below >= Math.min(height, 320) || below >= above
    ? { left, top: anchor.bottom + GAP, maxHeight: below }
    : { left, bottom: window.innerHeight - anchor.top + GAP, maxHeight: above };
}

/**
 * A small floating box next to the button that opened it. A click outside or Escape closes it, and focus returns to
 * where it was. The content brings its own role and accessible name.
 */
export function Popover({
  open,
  onClose,
  anchorRef,
  className,
  children,
}: {
  open: boolean;
  onClose: () => void;
  anchorRef: RefObject<HTMLElement | null>;
  className?: string;
  children: ReactNode;
}) {
  if (!open) return null;
  return (
    <OpenPopover onClose={onClose} anchorRef={anchorRef} className={className}>
      {children}
    </OpenPopover>
  );
}

function OpenPopover({ onClose, anchorRef, className, children }: { onClose: () => void; anchorRef: RefObject<HTMLElement | null>; className?: string; children: ReactNode }) {
  const boxRef = useRef<HTMLDivElement>(null);
  const [style, setStyle] = useState<CSSProperties>({ left: EDGE, top: EDGE });
  useLayer(boxRef, { open: true, onClose, trap: false });

  useLayoutEffect(() => {
    const update = () => {
      const anchor = anchorRef.current?.getBoundingClientRect();
      const box = boxRef.current;
      if (anchor && box) setStyle(place(anchor, box.offsetWidth, box.scrollHeight));
    };
    update();
    const observer = new ResizeObserver(update);
    if (boxRef.current) observer.observe(boxRef.current);
    window.addEventListener("resize", update);
    return () => {
      observer.disconnect();
      window.removeEventListener("resize", update);
    };
  }, [anchorRef]);

  useEffect(() => {
    const onPointerDown = (event: MouseEvent) => {
      const target = event.target as Node;
      if (!boxRef.current?.contains(target) && !anchorRef.current?.contains(target)) onClose();
    };
    document.addEventListener("mousedown", onPointerDown);
    return () => document.removeEventListener("mousedown", onPointerDown);
  }, [anchorRef, onClose]);

  return createPortal(
    <div ref={boxRef} tabIndex={-1} className={cx("ui-pop", className)} style={style}>
      {children}
    </div>,
    document.body,
  );
}
