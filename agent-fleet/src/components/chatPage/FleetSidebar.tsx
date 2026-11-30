import { CopilotSidebar, useAgent } from "@copilotkit/react-core/v2";
import { AttachmentMenuButton } from "@/components/chatPage/AttachmentMenuButton";
import { useProjectFolder } from "@/components/chatPage/projectFolder";

type ChatMessageLike = { id: string; content?: unknown };

/**
 * The chat, with thumbs up and down wired to the fleet: each is kept in the conversation's durable record with the
 * machine that answered, and the Machines settings count them per machine.
 */
export function FleetSidebar() {
  const { agent } = useAgent();
  const folder = useProjectFolder();

  function feedback(rating: "up" | "down", message: ChatMessageLike) {
    const threadId = agent?.threadId;
    if (!threadId) return;
    const excerpt = typeof message.content === "string" ? message.content.slice(0, 300) : "";
    void fetch(`/api/contexts/${threadId}/feedback`, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({ rating, messageId: message.id, excerpt }),
    }).catch(() => {});
  }

  return (
    <CopilotSidebar
      defaultOpen={true}
      attachments={{ enabled: true, accept: "image/*" }}
      input={{ addMenuButton: AttachmentMenuButton }}
      messageView={{
        assistantMessage: {
          onThumbsUp: (message) => feedback("up", message),
          onThumbsDown: (message) => feedback("down", message),
        },
      }}
      labels={{
        modalHeaderTitle: "Agent Fleet",
        welcomeMessageText: folder
          ? `Working on ${folder}. Ask anything about it, or pick a suggestion.`
          : "Hi! Describe a coding task and I'll route it to the right machine.",
      }}
    />
  );
}
