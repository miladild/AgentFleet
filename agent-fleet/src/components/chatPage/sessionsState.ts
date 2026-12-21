"use client";

import type { SessionSummary } from "@/wire/session";
import { createStore, useStore } from "../shared/store";
import type { PlanLink } from "./sessionModel";

/*
  The saved conversations as the parts read them. It lives apart from the source that fills it (sessionStore.ts, which
  talks to the chat library) so a page without the chat, such as the live view, can read it without loading that
  library and everything it brings.
*/

export type Sessions = {
  sessions: SessionSummary[];
  activeSessionId: string | null;
  /** The chat that was clicked and is still being opened. */
  openingId: string | null;
  /** The plan of each conversation that carried one, by conversation id. */
  livePlans: Record<string, PlanLink>;
  startNewChat: () => void;
  openSession: (id: string) => void;
  deleteSession: (id: string) => void;
};

export const sessionsStore = createStore<Sessions>({
  sessions: [],
  activeSessionId: null,
  openingId: null,
  livePlans: {},
  startNewChat: () => {},
  openSession: () => {},
  deleteSession: () => {},
});

export function useSessions(): Sessions {
  return useStore(sessionsStore);
}
