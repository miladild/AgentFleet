import type { RefObject } from "react";
import type { FlatMenuItem } from "./attachmentMenuItems";

/** The open menu: one button per item, under the plus button. */
export function AttachmentMenuPanel({
  menuId,
  menuRef,
  items,
  onRun,
}: {
  menuId: string;
  menuRef: RefObject<HTMLDivElement | null>;
  items: FlatMenuItem[];
  onRun: (item: FlatMenuItem) => void;
}) {
  return (
    <div
      id={menuId}
      ref={menuRef}
      role="menu"
      aria-label="Attachment actions"
      style={{
        position: "absolute",
        left: 0,
        bottom: "calc(100% + 8px)",
        zIndex: 1301,
        minWidth: 190,
        padding: 4,
        border: "1px solid var(--menu-border)",
        borderRadius: 8,
        background: "var(--menu-bg)",
        color: "var(--menu-text)",
        boxShadow: "var(--menu-shadow)",
      }}
    >
      {items.map((item, index) => (
        <button
          key={`${item.label}-${index}`}
          type="button"
          role="menuitem"
          onClick={() => onRun(item)}
          style={{
            display: "block",
            width: "100%",
            padding: "8px 10px",
            border: 0,
            borderRadius: 5,
            background: "transparent",
            color: "inherit",
            textAlign: "left",
            cursor: "pointer",
            fontSize: 14,
          }}
          onMouseEnter={(event) => {
            event.currentTarget.style.background = "var(--menu-hover)";
          }}
          onMouseLeave={(event) => {
            event.currentTarget.style.background = "transparent";
          }}
        >
          {item.label}
        </button>
      ))}
    </div>
  );
}
