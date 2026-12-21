import { useEffect, useMemo, useRef, useState } from "react";
import { afterPaint } from "../shared/afterPaint";
import { getResponse, sendJson } from "../shared/apiClient";
import { showToast } from "../ui/toast";
import type { SessionSummary } from "@/wire/session";
import { ACTIVE_SESSION_KEY, UNDO_WINDOW_MS, deletedMessage, withoutPending, type ChatAgent } from "./sessionModel";
import { createChatSelection } from "./chatSelection";
import { useResumeLastSession } from "./useResumeLastSession";
import { useSessionAutosave } from "./useSessionAutosave";

/** The saved conversations and the one open in the chat: listing, starting, opening and deleting them. */
export function useChatSession(agent: ChatAgent, isReady: boolean) {
  const [sessions, setSessions] = useState<SessionSummary[]>([]);
  const [activeSessionId, setActiveSessionId] = useState<string | null>(null);
  // Deletes waiting in their Undo window. The ref is what the toast's callbacks read, since they keep the render they
  // were made in; the state only redraws the list without them.
  const [pendingIds, setPendingIds] = useState<string[]>([]);
  const pendingRef = useRef<Set<string>>(new Set());
  const skipNextAutosaveRef = useRef(false);
  // The chat that was clicked and is not on screen yet: the list marks it at once, before the slow part of opening it.
  const [openingId, setOpeningId] = useState<string | null>(null);
  const [selection] = useState(createChatSelection);
  // The toast's Undo runs long after the render it was made in; it reads the chat as it is now from here.
  const latestRef = useRef({ activeSessionId, startNewChat: () => {}, openSession: (_id: string) => {}, deleteSession: (_id: string) => {} });
  useEffect(() => {
    latestRef.current = { activeSessionId, startNewChat, openSession, deleteSession };
  });

  useEffect(() => {
    getResponse("/api/sessions")
      .then((res) => res.json())
      .then((data: SessionSummary[]) => setSessions(data))
      .catch(() => {});
  }, []);

  // A page close or reload does not undo a delete: every delete still waiting is sent now. It goes with keepalive, so
  // the browser can finish the request after the page has gone. The hidden row is removed here too, in case the page
  // is kept in the back-forward cache.
  useEffect(() => {
    function flushDeletes() {
      const ids = [...pendingRef.current];
      if (ids.length === 0) return;
      for (const id of ids) {
        pendingRef.current.delete(id);
        fetch(`/api/sessions/${id}`, { method: "DELETE", keepalive: true }).catch(() => {});
      }
      setSessions((prev) => prev.filter((s) => !ids.includes(s.id)));
      setPendingIds([]);
    }
    window.addEventListener("pagehide", flushDeletes);
    return () => window.removeEventListener("pagehide", flushDeletes);
  }, []);

  useResumeLastSession({ agent, isReady, skipNextAutosaveRef, selection, setActiveSessionId });
  useSessionAutosave({ agent, isReady, activeSessionId, setActiveSessionId, setSessions, skipNextAutosaveRef });

  function pick(id: string | null) {
    selection.pick(id);
    setOpeningId(id);
  }

  // A chat clicked before the chat was ready opens as soon as it is.
  useEffect(() => {
    if (isReady && selection.opening) latestRef.current.openSession(selection.opening);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isReady]);

  function startNewChat() {
    if (!isReady) return;
    pick(null);
    skipNextAutosaveRef.current = true;
    agent.setMessages([]);
    agent.threadId = crypto.randomUUID();
    setActiveSessionId(null);
    localStorage.removeItem(ACTIVE_SESSION_KEY);
  }

  function openSession(id: string) {
    if (id === activeSessionId) {
      pick(null);
      return;
    }
    pick(id);
    if (!isReady) return;
    getResponse(`/api/sessions/${id}`)
      .then((res) => (res.ok ? res.json() : null))
      // Drawing a long chat holds the page for a moment, so the mark on the clicked row is painted first.
      .then(async (data: { id: string; messages: unknown[] } | null) => {
        await afterPaint();
        // Another chat was clicked, or a new one started, while this one was on its way.
        if (!selection.settle(id)) return;
        setOpeningId(null);
        if (!data) return;
        skipNextAutosaveRef.current = true;
        // The saved messages arrive as untyped JSON, and the agent's setter takes the agent's own message shape, which
        // this file does not declare; the list is passed through as never for that reason.
        agent.setMessages(data.messages as never);
        agent.threadId = data.id;
        setActiveSessionId(data.id);
        localStorage.setItem(ACTIVE_SESSION_KEY, data.id);
      })
      .catch(() => {
        if (selection.settle(id)) setOpeningId(null);
      });
  }

  /**
   * Hides the session and offers Undo for a few seconds. The backend delete is sent when the message expires, so Undo
   * costs nothing and needs no restore. An open chat is cleared at once, so nothing saves a session that is going.
   */
  function deleteSession(id: string) {
    if (pendingRef.current.has(id)) return;
    const title = sessions.find((s) => s.id === id)?.title ?? "Untitled";
    pendingRef.current.add(id);
    setPendingIds((ids) => [...ids, id]);
    // A chat still on its way counts as open: its open is given up, or it would arrive deleted and be saved again.
    const wasOpening = selection.remove(id);
    if (wasOpening) setOpeningId(null);
    const wasOpen = wasOpening || id === activeSessionId;
    if (wasOpen) startNewChat();

    showToast(deletedMessage(title), {
      duration: UNDO_WINDOW_MS,
      action: { label: "Undo", run: () => undoDelete(id, wasOpen) },
      onExpire: () => sendDelete(id, title),
    });
  }

  /** Brings the session back, and opens it again if the delete closed it and nothing else was started since. */
  function undoDelete(id: string, wasOpen: boolean) {
    if (!pendingRef.current.has(id)) return;
    pendingRef.current.delete(id);
    selection.restore(id);
    setPendingIds((ids) => ids.filter((x) => x !== id));
    const latest = latestRef.current;
    if (wasOpen && latest.activeSessionId === null && agent.messages.length === 0) latest.openSession(id);
  }

  function sendDelete(id: string, title: string) {
    if (!pendingRef.current.has(id)) return;
    sendJson(`/api/sessions/${id}`, "DELETE")
      .then((res) => {
        if (!res.ok && res.status !== 404) throw new Error(`The delete failed with status ${res.status}.`);
        setSessions((prev) => prev.filter((s) => s.id !== id));
      })
      .catch(() => {
        // The session was never removed from the list, so it is shown again; the message says why.
        selection.restore(id);
        showToast(`Could not delete "${title}". It is still in the list.`);
      })
      .finally(() => {
        pendingRef.current.delete(id);
        setPendingIds((ids) => ids.filter((x) => x !== id));
      });
  }

  // The same three functions for the life of the page, each calling the newest one, so whoever keeps them never acts
  // on an earlier chat.
  const [actions] = useState(() => ({
    startNewChat: () => latestRef.current.startNewChat(),
    openSession: (id: string) => latestRef.current.openSession(id),
    deleteSession: (id: string) => latestRef.current.deleteSession(id),
  }));

  const visibleSessions = useMemo(() => withoutPending(sessions, pendingIds), [sessions, pendingIds]);
  return { sessions: visibleSessions, activeSessionId, openingId, ...actions };
}
