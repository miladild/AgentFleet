import { useEffect, useRef, type Dispatch, type SetStateAction } from "react";
import { sendJson } from "../shared/apiClient";
import type { SessionSummary } from "@/wire/session";
import { ACTIVE_SESSION_KEY, AUTOSAVE_DEBOUNCE_MS, deriveTitle, upsertSession, type ChatAgent } from "./sessionModel";

type AutosaveOptions = {
  agent: ChatAgent;
  isReady: boolean;
  activeSessionId: string | null;
  setActiveSessionId: (id: string) => void;
  setSessions: Dispatch<SetStateAction<SessionSummary[]>>;
  skipNextAutosaveRef: { current: boolean };
};

// The largest body a request sent while the page goes away may carry; a larger one is sent as an ordinary request.
const KEEPALIVE_LIMIT = 60_000;

/**
 * Debounced autosave whenever the active conversation's messages change. A change still waiting for its save is not
 * dropped when the chat is switched, cleared or the page goes away: it is saved at once, under the chat it belongs to.
 */
export function useSessionAutosave({
  agent,
  isReady,
  activeSessionId,
  setActiveSessionId,
  setSessions,
  skipNextAutosaveRef,
}: AutosaveOptions) {
  const saveTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  // The save that waits for the debounce, ready to be sent early. Cleared once it has been sent.
  const pendingSaveRef = useRef<((leaving: boolean) => void) | null>(null);

  useEffect(() => {
    function flush() {
      pendingSaveRef.current?.(true);
    }
    window.addEventListener("pagehide", flush);
    return () => window.removeEventListener("pagehide", flush);
  }, []);

  useEffect(() => {
    if (!isReady) return;
    if (skipNextAutosaveRef.current) {
      skipNextAutosaveRef.current = false;
      // Another chat was opened or a new one started before the last change was saved: save it now.
      pendingSaveRef.current?.(false);
      return;
    }
    if (agent.messages.length === 0) return;

    // What to save is taken now: by the time it is sent early, the chat may already show another conversation.
    const messages = agent.messages;
    const savedId = activeSessionId;
    const threadId = agent.threadId;

    function save(leaving: boolean) {
      pendingSaveRef.current = null;
      if (saveTimerRef.current) clearTimeout(saveTimerRef.current);
      // A new chat's first run already used agent.threadId, so that is its id.
      const id = savedId ?? threadId ?? agent.threadId ?? crypto.randomUUID();
      // Only the debounced save makes a new chat the open one: an early save is for a chat that is being left.
      if (!savedId && !leaving && agent.threadId === id) {
        setActiveSessionId(id);
        localStorage.setItem(ACTIVE_SESSION_KEY, id);
      }

      const body = { title: deriveTitle(messages), messages };
      const keepalive = leaving && JSON.stringify(body).length < KEEPALIVE_LIMIT;
      sendJson(`/api/sessions/${id}`, "PUT", body, keepalive ? { keepalive: true } : {})
        .then((res) => res.json())
        .then((summary: SessionSummary) => {
          setSessions((prev) => upsertSession(prev, summary));
        })
        .catch(() => {});
    }

    if (saveTimerRef.current) clearTimeout(saveTimerRef.current);
    pendingSaveRef.current = save;
    saveTimerRef.current = setTimeout(() => save(false), AUTOSAVE_DEBOUNCE_MS);

    return () => {
      // The next change brings a newer save, or a switch sends this one early; either way the timer is not needed.
      if (saveTimerRef.current) clearTimeout(saveTimerRef.current);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agent.messages, isReady, activeSessionId]);
}
