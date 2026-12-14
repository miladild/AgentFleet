"use client";

import { CopilotChat } from "@copilotkit/react-core/v2";
import { AttachmentMenuButton } from "../chatPage/AttachmentMenuButton";
import { useProjectFolder } from "../chatPage/projectFolder";
import { FleetMessageView } from "./FleetMessageView";
import { FleetWelcome } from "./FleetWelcome";

/** The chat itself, filling the box a layout gives it: image attachments, the plus menu, feedback and the start screen. */
export function FleetChat() {
  const folder = useProjectFolder();
  return (
    <CopilotChat
      className="fleet-chat"
      attachments={{ enabled: true, accept: "image/*" }}
      input={{ addMenuButton: AttachmentMenuButton }}
      messageView={FleetMessageView as never}
      welcomeScreen={FleetWelcome}
      labels={{
        modalHeaderTitle: "Agent Fleet",
        welcomeMessageText: folder
          ? `Working on ${folder}. Ask anything about it, or pick a suggestion.`
          : "Hi! Describe a coding task and I'll route it to the right machine.",
      }}
    />
  );
}
