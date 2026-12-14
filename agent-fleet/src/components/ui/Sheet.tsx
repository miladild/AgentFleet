"use client";

import { useId, useRef, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { Button } from "./Button";
import { cx } from "./cx";
import { useLayer } from "./useLayer";

export type SheetProps = {
  open: boolean;
  onClose: () => void;
  side?: "left" | "right";
  /** A CSS width; the sheet never gets wider than the window. */
  width?: string;
  /** Stacking order. A sheet opened over another one needs the higher number. */
  zIndex?: number;
  className?: string;
  children: ReactNode;
} & (
  | { title: ReactNode; label?: undefined; headerExtra?: ReactNode }
  // Without a title the sheet draws no header: the content brings its own, and `label` names the dialog.
  | { title?: undefined; label: string; headerExtra?: undefined }
);

/** A panel that slides in from a side over the page: the side sheet of the panels and the drawer of narrow windows. */
export function Sheet({ open, onClose, side = "right", width, zIndex = 50, className, children, ...header }: SheetProps) {
  if (!open) return null;
  return (
    <OpenSheet onClose={onClose} side={side} width={width} zIndex={zIndex} className={className} {...header}>
      {children}
    </OpenSheet>
  );
}

function OpenSheet({ onClose, side, width, zIndex, className, children, title, label, headerExtra }: Omit<SheetProps, "open">) {
  const boxRef = useRef<HTMLDivElement>(null);
  const titleId = useId();
  useLayer(boxRef, { open: true, onClose });

  return createPortal(
    <>
      <div className="ui-scrim" style={{ zIndex }} onClick={onClose} />
      <div
        ref={boxRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={title === undefined ? undefined : titleId}
        aria-label={label}
        tabIndex={-1}
        className={cx("ui-sheet", `ui-sheet-${side}`, className)}
        style={{ zIndex, ...(width ? { width: `min(${width}, 100%)` } : {}) }}
      >
        {title !== undefined && (
          <header className="ui-sheet-head">
            <h2 id={titleId}>{title}</h2>
            <div className="flex min-w-0 flex-1 items-center gap-2">{headerExtra}</div>
            <Button variant="ghost" iconOnly icon="close" aria-label="Close" onClick={onClose} />
          </header>
        )}
        {children}
      </div>
    </>,
    document.body,
  );
}

/** The scrolling middle of a sheet. */
export function SheetBody({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cx("ui-sheet-body", className)}>{children}</div>;
}
