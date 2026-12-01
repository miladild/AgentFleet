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
        border: "1px solid #404040",
        borderRadius: 8,
        background: "#1f1f1f",
        color: "#f5f5f5",
        boxShadow: "0 10px 30px rgba(0, 0, 0, 0.45)",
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
            event.currentTarget.style.background = "#333333";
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
