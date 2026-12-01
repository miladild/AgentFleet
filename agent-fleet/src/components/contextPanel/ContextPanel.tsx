"use client";

import { useState } from "react";
import { useAgent } from "@copilotkit/react-core/v2";
import type { Inspection } from "./contextModel";
import { ContextHeader } from "./ContextHeader";
import { ContextRecordBody } from "./ContextRecordBody";
import { useContextActions } from "./useContextActions";
import { useContextRecord } from "./useContextRecord";
import { useOpenContextEvent } from "./useOpenContextEvent";

/** The durable record of the current chat: what is pinned, what the next agent would receive, what each
 * agent actually received, the files earlier work produced (and whether they still match), and the timeline. */
export function ContextPanel() {
  const { agent } = useAgent();
  const [open, setOpen] = useState(false);
  const [data, setData] = useState<Inspection | null>(null);
  // Set when a plan opens its own context from the Plans panel; null shows the chat's own record.
  const [viewing, setViewing] = useState<string | null>(null);
  const threadId = viewing ?? agent.threadId;

  useOpenContextEvent({ setViewing, setData, setOpen });
  const { deliveries, missing, load } = useContextRecord({ threadId, open, setData });
  const actions = useContextActions({ threadId, load });

  function showChat() {
    setViewing(null);
    setData(null);
  }

  return (
    <>
      <button
        type="button"
        onClick={() => {
          showChat();
          setOpen(true);
        }}
        title="The durable record of this chat: pinned decisions, handoffs, files, and what each agent was given"
        className="rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        Context
      </button>

      {open && (
        <div
          className="fixed inset-y-0 left-0 right-[420px] z-[60] flex items-center justify-center bg-black/60 p-6"
          onClick={() => setOpen(false)}
        >
          <div
            className="bg-neutral-900 text-neutral-100 rounded-lg max-w-3xl w-full max-h-[85vh] overflow-y-auto p-6 space-y-5"
            onClick={(e) => e.stopPropagation()}
          >
            <ContextHeader
              viewing={viewing !== null}
              threadId={threadId}
              exportable={data !== null}
              onBack={showChat}
              onClose={() => setOpen(false)}
            />

            {missing && (
              <p className="text-sm text-neutral-500">
                Nothing is recorded for this chat yet. Send a message, and everything that happens from then on (which machine
                answered, tool calls, decisions, plans) is kept here.
              </p>
            )}

            {data && <ContextRecordBody data={data} deliveries={deliveries} actions={actions} />}
          </div>
        </div>
      )}
    </>
  );
}
