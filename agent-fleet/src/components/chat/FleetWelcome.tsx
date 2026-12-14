"use client";

import type { ComponentProps } from "react";
import { CopilotChatView } from "@copilotkit/react-core/v2";
import { SetupBanner } from "../setup/SetupBanner";
import { FleetLede } from "./FleetLede";
import { ChatOutlet } from "./outlets";

/**
 * The start screen of an empty chat: the welcome line, what is missing before the fleet can answer, what a layout
 * adds, and the suggestions, with the message box kept at the bottom where it stays once the chat starts.
 */
export function FleetWelcome({ input, suggestionView }: ComponentProps<typeof CopilotChatView.WelcomeScreen>) {
  return (
    <div data-testid="copilot-welcome-screen" className="fleet-home">
      <div className="fleet-home-scroll">
        <div className="fleet-home-inner">
          <CopilotChatView.WelcomeMessage className="fleet-home-title" />
          <FleetLede />
          <SetupBanner />
          <ChatOutlet name="home-extra" />
          <div className="fleet-home-suggestions">{suggestionView}</div>
        </div>
      </div>
      <div className="fleet-home-input">{input}</div>
    </div>
  );
}
