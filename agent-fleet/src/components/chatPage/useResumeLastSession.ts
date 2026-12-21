import { useEffect, useRef } from "react";
import type { ChatSelection } from "./chatSelection";
import { getResponse } from "../shared/apiClient";
import { ACTIVE_SESSION_KEY, isStaleSession, type ChatAgent } from "./sessionModel";

type ResumeOptions = {
  agent: ChatAgent;
  isReady: boolean;
  skipNextAutosaveRef: { current: boolean };
  /** What the user picked or deleted in the meantime; any of that wins over the remembered chat. */
  selection: ChatSelection;
  setActiveSessionId: (id: string) => void;
};

/**
 * Initial load: resumes whichever session was active last (if any, if it still exists, and if it was used in the last
 * twelve hours), so a page reload doesn't silently drop you into a blank chat.
 */
export function useResumeLastSession({ agent, isReady, skipNextAutosaveRef, selection, setActiveSessionId }: ResumeOptions) {
  const hydratedRef = useRef(false);

  useEffect(() => {
    if (!isReady || hydratedRef.current) return;
    hydratedRef.current = true;

    const lastId = localStorage.getItem(ACTIVE_SESSION_KEY);
    if (!lastId || selection.opening) return;
    const stillWanted = selection.resume(lastId);

    getResponse(`/api/sessions/${lastId}`)
      .then((res) => (res.ok ? res.json() : null))
      .then((data: { id: string; messages: unknown[]; updatedAtUtc?: string } | null) => {
        // Another chat was opened or started, or a message sent, while this one was on its way.
        if (!stillWanted() || agent.messages.length > 0) return;
        // An old conversation is not resumed: the page opened days later on "which model are you?" answered by a
        // model the machine no longer runs. It stays in the list, one click away.
        if (!data || isStaleSession(data.updatedAtUtc, Date.now())) {
          localStorage.removeItem(ACTIVE_SESSION_KEY);
          return;
        }
        skipNextAutosaveRef.current = true;
        agent.setMessages(data.messages as never);
        // The chat's id IS the AG-UI thread id: the backend journals every run under it, so a resumed
        // chat keeps its durable context (decisions, plans, artifacts) instead of starting a new one.
        agent.threadId = data.id;
        setActiveSessionId(data.id);
      })
      .catch(() => {});
    // agent identity is stable across the component's lifetime; only isReady gates this.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isReady]);
}
