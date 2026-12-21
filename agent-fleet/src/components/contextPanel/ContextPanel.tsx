"use client";

import { useState } from "react";
import { useAgent } from "@copilotkit/react-core/v2";
import type { Inspection } from "@/wire/context";
import { openPanel, usePanel } from "../panels/panelStore";
import { Button, type ButtonVariant } from "../ui/Button";
import { Sheet, SheetBody } from "../ui/Sheet";
import { ContextHeader } from "./ContextHeader";
import { ContextRecordBody } from "./ContextRecordBody";
import { useContextActions } from "./useContextActions";
import { useContextRecord } from "./useContextRecord";
import { useOpenContextEvent } from "./useOpenContextEvent";

const NO_AGENT_UPDATES: [] = [];

/** Opens the durable record of the current chat. */
export function ContextButton({ className, variant = "ghost" }: { className?: string; variant?: ButtonVariant }) {
  return (
    <Button
      size="sm"
      variant={variant}
      icon="book"
      className={className}
      title="The durable record of this chat: pinned decisions, handoffs, files, and what each agent was given"
      onClick={() => openPanel("context")}
    >
      Context
    </Button>
  );
}

/** The durable record of the current chat: what is pinned, what the next agent would receive, what each
 * agent actually received, the files earlier work produced (and whether they still match), and the timeline. */
export function ContextSheet() {
  const { open, zIndex, setOpen } = usePanel("context");
  // Closed, the panel only needs the chat's thread id when it opens, which redraws it anyway; so it follows the chat's
  // updates only while open, rather than being redrawn on each streamed token of every reply.
  const { agent } = useAgent({ updates: open ? undefined : NO_AGENT_UPDATES });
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

  // The next opening starts at the chat's own record again.
  function close() {
    showChat();
    setOpen(false);
  }

  return (
    <Sheet open={open} onClose={close} zIndex={zIndex} label="Context of this chat">
      <SheetBody className="ctx-body-stack">
        <ContextHeader viewing={viewing !== null} threadId={threadId} exportable={data !== null} onBack={showChat} onClose={close} />

        {missing && (
          <p className="panel-empty">
            Nothing is recorded for this chat yet. Send a message, and everything that happens from then on (which machine
            answered, tool calls, decisions, plans) is kept here.
          </p>
        )}

        {data && <ContextRecordBody data={data} deliveries={deliveries} actions={actions} />}
      </SheetBody>
    </Sheet>
  );
}
