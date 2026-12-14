"use client";

import { useRef, useState, useId } from "react";
import type { ButtonHTMLAttributes, PointerEvent as ReactPointerEvent } from "react";
import { useCopilotChatConfiguration, type ToolsMenuItem } from "@copilotkit/react-core/v2";
import { flattenMenuItems, type FlatMenuItem } from "./attachmentMenuItems";
import { AttachmentMenuPanel } from "./AttachmentMenuPanel";
import { ChatOutlet } from "../chat/outlets";
import { useAttachmentMenuEffects } from "./useAttachmentMenuEffects";

type AttachmentMenuButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  toolsMenu?: (ToolsMenuItem | "-")[];
  onAddFile?: () => void;
};

/** The plus button that opens the chat's attachment and tools menu; it is disabled when there is nothing to show. */
export function AttachmentMenuButton({
  className,
  toolsMenu,
  onAddFile,
  disabled,
  ...buttonProps
}: AttachmentMenuButtonProps) {
  const labels = useCopilotChatConfiguration()?.labels;
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);
  const menuId = useId();

  const menuItems: FlatMenuItem[] = [
    ...(onAddFile
      ? [{ label: labels?.chatInputToolbarAddButtonLabel ?? "Add attachments", action: onAddFile }]
      : []),
    ...flattenMenuItems(toolsMenu),
  ];
  const inactive = disabled || menuItems.length === 0;

  useAttachmentMenuEffects({ open, setOpen, containerRef, triggerRef, menuRef });

  function toggleMenu(event: ReactPointerEvent<HTMLButtonElement>) {
    event.preventDefault();
    event.stopPropagation();
    if (!disabled && menuItems.length > 0) setOpen((current) => !current);
  }

  function runMenuItem(item: FlatMenuItem) {
    item.action?.();
    setOpen(false);
    triggerRef.current?.focus();
  }

  return (
    <div className="fleet-composer-tools">
      <div ref={containerRef} style={{ position: "relative" }}>
        <button
          {...buttonProps}
          ref={triggerRef}
          type="button"
          disabled={inactive}
          aria-haspopup="menu"
          aria-expanded={open}
          aria-controls={open ? menuId : undefined}
          data-testid="copilot-add-menu-button"
          className={className}
          onClick={toggleMenu}
          style={{
            display: "inline-flex",
            alignItems: "center",
            justifyContent: "center",
            width: 36,
            height: 36,
            marginLeft: 4,
            borderRadius: "9999px",
            color: "inherit",
            cursor: inactive ? "not-allowed" : "pointer",
            opacity: inactive ? 0.5 : 1,
            ...buttonProps.style,
          }}
        >
          <span aria-hidden="true" style={{ fontSize: 24, lineHeight: 1, fontWeight: 300 }}>
            +
          </span>
        </button>

        {open && <AttachmentMenuPanel menuId={menuId} menuRef={menuRef} items={menuItems} onRun={runMenuItem} />}
      </div>
      <ChatOutlet name="composer-tools" />
    </div>
  );
}
