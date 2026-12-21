"use client";

import { useEffect, useState } from "react";
import { ChatFill, useChatOutlet } from "../chat/outlets";
// The store alone, not its source: this is mounted on the live view too, which does not load the chat library.
import { useSessions } from "../chatPage/sessionsState";
import { sortApprovals } from "./approvalPresentation";
import { ApprovalCard } from "./ApprovalCard";
import { publishApprovals } from "./approvalStore";
import { REQUEST_TIMEOUT_MS, useApprovalList, type Shown } from "./useApprovalList";
import { sendJson } from "../shared/apiClient";
import { useModalOpen } from "../ui/useLayer";

/**
 * The chat tool calls that wait for the user's answer. It is mounted in every page, so a request that arrives while the
 * user is on the other page is still seen.
 *
 * A request for the open chat is shown at the end of its conversation, where the user is reading, while that end is on
 * screen and no sheet, drawer or menu covers the chat. Every other request, and one for a chat whose end is scrolled
 * away or covered, is shown in a fixed box on top of the page. So a request is always on screen and answerable. The list is read every two seconds while the
 * tab is visible.
 */
export function ApprovalPrompts() {
  const { items, setItems, now, answered, load } = useApprovalList();
  const [failures, setFailures] = useState<Record<string, string>>({});
  const activeChatId = useSessions().activeSessionId;
  const tail = useChatOutlet("thread-tail");
  const tailShown = useShownOnScreen(tail);
  // A sheet or drawer lies over the chat behind a scrim: a card left at the chat's end could not be clicked.
  const chatCovered = useModalOpen();

  useEffect(() => {
    publishApprovals(items);
  }, [items]);

  async function decide(item: Shown, decision: "approve" | "reject") {
    answered.current.add(item.id);
    setItems((current) => current.filter((candidate) => candidate.id !== item.id));

    let sent = false;
    try {
      const response = await sendJson(`/api/approvals/${item.id}/${decision}`, "POST", undefined, {
        cache: "no-store",
        signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
      });
      // A 404 means the request was already answered or ran out: it is gone either way, so it is not a failure.
      sent = response.ok || response.status === 404;
    } catch {
      sent = false;
    }

    if (!sent) {
      answered.current.delete(item.id);
      setItems((current) => (current.some((candidate) => candidate.id === item.id) ? current : sortApprovals([...current, item])));
      setFailures((current) => ({ ...current, [item.id]: "Could not send your answer. Try again." }));
    }
    await load();
  }

  const inChat = (item: Shown) => tailShown && !chatCovered && activeChatId !== null && item.contextId === activeChatId;
  const inline = items.filter(inChat);
  const floating = items.filter((item) => !inChat(item));

  const card = (item: Shown) => (
    <ApprovalCard
      key={item.id}
      item={item}
      now={now}
      failure={failures[item.id]}
      onDecide={(decision) => void decide(item, decision)}
    />
  );

  return (
    <>
      {inline.length > 0 && (
        <ChatFill name="thread-tail">
          <div role="group" aria-label="Waiting in this chat" className="approval-inline">
            {inline.map(card)}
          </div>
        </ChatFill>
      )}
      {floating.length > 0 && (
        <section aria-label="Approval requests" aria-live="assertive" className="approval-float">
          {floating.map(card)}
        </section>
      )}
    </>
  );
}

/** Whether the element is on screen: false while there is none, or while it is scrolled away or hidden by a closed drawer. */
function useShownOnScreen(node: HTMLElement | null): boolean {
  const [shown, setShown] = useState(false);
  useEffect(() => {
    if (!node) return;
    const observer = new IntersectionObserver(([entry]) => setShown(entry.isIntersecting));
    observer.observe(node);
    return () => observer.disconnect();
  }, [node]);
  return node !== null && shown;
}
