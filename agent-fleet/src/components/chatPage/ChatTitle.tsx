"use client";

import { cx } from "../ui/cx";
import { useSessions } from "./sessionStore";

/** The name of the chat on screen, as the page's heading. */
export function ChatTitle({ className }: { className?: string }) {
  const { sessions, activeSessionId } = useSessions();
  const title = sessions.find((session) => session.id === activeSessionId)?.title ?? "New chat";
  return (
    <h1 className={cx("min-w-0 truncate text-[14.5px] font-semibold", className)} title={title}>
      {title}
    </h1>
  );
}
