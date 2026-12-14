"use client";

import type { ComponentProps } from "react";
import { CopilotChatMessageView, useAgent } from "@copilotkit/react-core/v2";
import { sendJson } from "../shared/apiClient";
import { ChatOutlet } from "./outlets";

type ChatMessageLike = { id: string; content?: unknown };

/**
 * The conversation, with thumbs up and down wired to the fleet: each is kept in the conversation's durable record
 * with the machine that answered, and the Machines settings count them per machine.
 */
export function FleetMessageView(props: ComponentProps<typeof CopilotChatMessageView>) {
  const { agent } = useAgent({ updates: [] });

  function feedback(rating: "up" | "down", message: ChatMessageLike) {
    const threadId = agent?.threadId;
    if (!threadId) return;
    const excerpt = typeof message.content === "string" ? message.content.slice(0, 300) : "";
    void sendJson(`/api/contexts/${threadId}/feedback`, "POST", { rating, messageId: message.id, excerpt }).catch(() => {});
  }

  return (
    <>
      <CopilotChatMessageView
        {...props}
        assistantMessage={{
          onThumbsUp: (message) => feedback("up", message),
          onThumbsDown: (message) => feedback("down", message),
        }}
      />
      <ChatOutlet name="thread-tail" />
    </>
  );
}
