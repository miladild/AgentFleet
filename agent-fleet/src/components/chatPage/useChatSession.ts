import { useEffect, useRef, useState, type MouseEvent } from "react";
import { getResponse, sendJson } from "../shared/apiClient";
import type { SessionSummary } from "@/wire/session";
import { ACTIVE_SESSION_KEY, type ChatAgent } from "./sessionModel";
import { useResumeLastSession } from "./useResumeLastSession";
import { useSessionAutosave } from "./useSessionAutosave";

/** The saved conversations and the one open in the chat: listing, starting, opening and deleting them. */
export function useChatSession(agent: ChatAgent, isReady: boolean) {
  const [sessions, setSessions] = useState<SessionSummary[]>([]);
  const [activeSessionId, setActiveSessionId] = useState<string | null>(null);
  const skipNextAutosaveRef = useRef(false);

  useEffect(() => {
    getResponse("/api/sessions")
      .then((res) => res.json())
      .then((data: SessionSummary[]) => setSessions(data))
      .catch(() => {});
  }, []);

  useResumeLastSession({ agent, isReady, skipNextAutosaveRef, setActiveSessionId });
  useSessionAutosave({ agent, isReady, activeSessionId, setActiveSessionId, setSessions, skipNextAutosaveRef });

  function startNewChat() {
    if (!isReady) return;
    skipNextAutosaveRef.current = true;
    agent.setMessages([]);
    agent.threadId = crypto.randomUUID();
    setActiveSessionId(null);
    localStorage.removeItem(ACTIVE_SESSION_KEY);
  }

  function openSession(id: string) {
    if (!isReady || id === activeSessionId) return;
    getResponse(`/api/sessions/${id}`)
      .then((res) => (res.ok ? res.json() : null))
      .then((data: { id: string; messages: unknown[] } | null) => {
        if (!data) return;
        skipNextAutosaveRef.current = true;
        // The saved messages arrive as untyped JSON, and the agent's setter takes the agent's own message shape, which
        // this file does not declare; the list is passed through as never for that reason.
        agent.setMessages(data.messages as never);
        agent.threadId = data.id;
        setActiveSessionId(data.id);
        localStorage.setItem(ACTIVE_SESSION_KEY, data.id);
      })
      .catch(() => {});
  }

  function deleteSession(id: string, event: MouseEvent) {
    event.stopPropagation();
    sendJson(`/api/sessions/${id}`, "DELETE")
      .then(() => {
        setSessions((prev) => prev.filter((s) => s.id !== id));
        if (id === activeSessionId) startNewChat();
      })
      .catch(() => {});
  }

  return { sessions, activeSessionId, startNewChat, openSession, deleteSession };
}
