"use client";

import { Button } from "../ui/Button";
import { useSessions } from "./sessionStore";

/** Starts an empty chat. */
export function NewChatButton({ iconOnly, wide, className, onNavigate }: { iconOnly?: boolean; wide?: boolean; className?: string; onNavigate?: () => void }) {
  const { startNewChat } = useSessions();
  return (
    <Button
      variant={iconOnly ? "ghost" : "primary"}
      icon="plus"
      iconOnly={iconOnly}
      wide={wide}
      className={className}
      aria-label={iconOnly ? "New chat" : undefined}
      title="New chat"
      onClick={() => {
        startNewChat();
        onNavigate?.();
      }}
    >
      {!iconOnly && "New chat"}
    </Button>
  );
}
