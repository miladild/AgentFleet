"use client";

import { useEffect } from "react";
import { useAgent, UseAgentUpdate } from "@copilotkit/react-core/v2";
import { sessionsStore } from "./sessionsState";
import { useChatSession } from "./useChatSession";
import { useLivePlans } from "./useLivePlans";

export { useSessions, type Sessions } from "./sessionsState";

/**
 * Keeps the saved conversations: resuming, saving and listing them. It must be mounted exactly once, whatever the
 * layout shows, or a chat would not be saved while the list is closed.
 */
export function useSessionsSource() {
  const { agent, isReady } = useAgent({ updates: [UseAgentUpdate.OnMessagesChanged] });
  const chat = useChatSession(agent, isReady);
  const livePlans = useLivePlans();
  const { sessions, activeSessionId, openingId } = chat;

  useEffect(() => {
    sessionsStore.set({ ...chat, livePlans });
  }, [sessions, activeSessionId, openingId, livePlans, isReady]);
}
