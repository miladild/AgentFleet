import { useState } from "react";
import { sendJson } from "../shared/apiClient";

type ContextActionsOptions = {
  threadId: string | null | undefined;
  load: () => Promise<void>;
};

/** Pinning, unpinning and summarising the chat's record, with the note each one leaves behind. */
export function useContextActions({ threadId, load }: ContextActionsOptions) {
  const [text, setText] = useState("");
  const [asConstraint, setAsConstraint] = useState(false);
  const [note, setNote] = useState<string | null>(null);

  async function pin() {
    if (!text.trim() || !threadId) return;
    const res = await sendJson(`/api/contexts/${threadId}/decisions`, "POST", { text, category: asConstraint ? "constraint" : "decision" });
    if (res.ok) {
      setText("");
      setNote("Pinned. Every agent that continues this work will receive it.");
      await load();
    } else {
      setNote("Could not pin that. Send a message in this chat first so it has a record.");
    }
  }

  async function unpin(eventId: number) {
    if (!threadId) return;
    const res = await sendJson(`/api/contexts/${threadId}/events/${eventId}/pin?pinned=false`, "POST", {});
    setNote(res.ok ? "Unpinned. The record keeps it, but agents no longer receive it." : "Could not unpin that.");
    await load();
  }

  async function compact() {
    if (!threadId) return;
    const res = await sendJson(`/api/contexts/${threadId}/compact`, "POST", {});
    const body = await res.json().catch(() => ({}));
    setNote(body.compacted ? "Older history summarised. Nothing was deleted." : (body.message ?? "Nothing to summarise yet."));
    await load();
  }

  return { text, setText, asConstraint, setAsConstraint, note, pin, unpin, compact };
}

/** The value useContextActions returns, shared by the pin form and the pinned list. */
export type ContextActions = ReturnType<typeof useContextActions>;
