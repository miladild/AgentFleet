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

/** Debounced autosave whenever the active conversation's messages change. */
export function useSessionAutosave({
  agent,
  isReady,
  activeSessionId,
  setActiveSessionId,
  setSessions,
  skipNextAutosaveRef,
}: AutosaveOptions) {
  const saveTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  useEffect(() => {
    if (!isReady) return;
    if (skipNextAutosaveRef.current) {
      skipNextAutosaveRef.current = false;
      return;
    }
    if (agent.messages.length === 0) return;

    if (saveTimerRef.current) clearTimeout(saveTimerRef.current);
    saveTimerRef.current = setTimeout(() => {
      // A new chat's first run already used agent.threadId, so that is its id.
      const id = activeSessionId ?? agent.threadId ?? crypto.randomUUID();
      if (!activeSessionId) {
        setActiveSessionId(id);
        localStorage.setItem(ACTIVE_SESSION_KEY, id);
      }

      const title = deriveTitle(agent.messages);
      sendJson(`/api/sessions/${id}`, "PUT", { title, messages: agent.messages })
        .then((res) => res.json())
        .then((summary: SessionSummary) => {
          setSessions((prev) => upsertSession(prev, summary));
        })
        .catch(() => {});
    }, AUTOSAVE_DEBOUNCE_MS);

    return () => {
      if (saveTimerRef.current) clearTimeout(saveTimerRef.current);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agent.messages, isReady, activeSessionId]);
}
