"use client";

import { useEffect } from "react";
import { useAgent, UseAgentUpdate } from "@copilotkit/react-core/v2";
import type { SessionSummary } from "@/wire/session";
import { createStore, useStore } from "../shared/store";
import type { PlanLink } from "./sessionModel";
import { useChatSession } from "./useChatSession";
import { useLivePlans } from "./useLivePlans";

export type Sessions = {
  sessions: SessionSummary[];
  activeSessionId: string | null;
  /** The plan of each conversation that carried one, by conversation id. */
  livePlans: Record<string, PlanLink>;
  startNewChat: () => void;
  openSession: (id: string) => void;
  deleteSession: (id: string) => void;
};

const store = createStore<Sessions>({
  sessions: [],
  activeSessionId: null,
  livePlans: {},
  startNewChat: () => {},
  openSession: () => {},
  deleteSession: () => {},
});

/**
 * Keeps the saved conversations: resuming, saving and listing them. It must be mounted exactly once, whatever the
 * layout shows, or a chat would not be saved while the list is closed.
 */
export function useSessionsSource() {
  const { agent, isReady } = useAgent({ updates: [UseAgentUpdate.OnMessagesChanged] });
  const chat = useChatSession(agent, isReady);
  const livePlans = useLivePlans();
  const { sessions, activeSessionId } = chat;

  useEffect(() => {
    store.set({ ...chat, livePlans });
  }, [sessions, activeSessionId, livePlans, isReady]);
}

export function useSessions(): Sessions {
  return useStore(store);
}
