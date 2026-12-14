import type { RefObject } from "react";
import type { FlatMenuItem } from "./attachmentMenuItems";

/** The open menu: one button per item, above the plus button. Its look is in styles/chat.css. */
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
    <div id={menuId} ref={menuRef} role="menu" aria-label="Attachment actions" className="fleet-attach-menu">
      {items.map((item, index) => (
        <button key={`${item.label}-${index}`} type="button" role="menuitem" className="fleet-attach-item" onClick={() => onRun(item)}>
          {item.label}
        </button>
      ))}
    </div>
  );
}
