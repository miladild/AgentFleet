"use client";

import { useMemo, type ComponentProps } from "react";
import { CopilotChatMessageView, useAgent } from "@copilotkit/react-core/v2";
import { sendJson } from "../shared/apiClient";
import { createFeedbackSlot } from "./feedbackSlot";
import { ChatOutlet } from "./outlets";

/**
 * The conversation, with thumbs up and down wired to the fleet: each is kept in the conversation's durable record
 * with the machine that answered, and the Machines settings count them per machine.
 */
export function FleetMessageView(props: ComponentProps<typeof CopilotChatMessageView>) {
  const { agent } = useAgent({ updates: [] });
  // One object for the life of the chat: a new one on each streamed token would redraw every earlier reply.
  const assistantMessage = useMemo(
    () =>
      createFeedbackSlot(
        () => agent?.threadId,
        (threadId, body) => void sendJson(`/api/contexts/${threadId}/feedback`, "POST", body).catch(() => {}),
      ),
    [agent],
  );

  return (
    <>
      <CopilotChatMessageView {...props} assistantMessage={assistantMessage} />
      <ChatOutlet name="thread-tail" />
    </>
  );
}
