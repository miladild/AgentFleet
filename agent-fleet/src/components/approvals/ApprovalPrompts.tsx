"use client";

import { useEffect, useState } from "react";
import { sortApprovals } from "./approvalPresentation";
import { ApprovalCard } from "./ApprovalCard";
import { publishApprovals } from "./approvalStore";
import { REQUEST_TIMEOUT_MS, useApprovalList, type Shown } from "./useApprovalList";
import { sendJson } from "../shared/apiClient";

/**
 * The chat tool calls that wait for the user's answer. It is mounted in every page, so a request that arrives while the
 * user is on the other page is still seen. The list is read every two seconds while the tab is visible.
 */
export function ApprovalPrompts() {
  const { items, setItems, now, answered, load } = useApprovalList();
  const [failures, setFailures] = useState<Record<string, string>>({});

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

  if (items.length === 0) return null;

  return (
    <section
      aria-label="Approval requests"
      aria-live="assertive"
      className="fixed inset-x-4 top-4 z-[6100] flex max-h-[50vh] flex-col gap-3 overflow-y-auto sm:left-auto sm:w-96"
    >
      {items.map((item) => (
        <ApprovalCard
          key={item.id}
          item={item}
          now={now}
          failure={failures[item.id]}
          onDecide={(decision) => void decide(item, decision)}
        />
      ))}
    </section>
  );
}
