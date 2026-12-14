"use client";

import { useState } from "react";
import {
  ChatSlot,
  ChatTitle,
  ChatFill,
  ConfigButton,
  ContextButton,
  HelpButton,
  HubModeToggle,
  LiveViewLink,
  LogsButton,
  MachinesButton,
  NeedsYou,
  NewChatButton,
  PlanModeToggle,
  PlansButton,
  ProjectFolder,
  RunningPlans,
  SessionsList,
  SinceYouLooked,
  ThemeSwitch,
} from "../../parts";
import { Button } from "../../ui/Button";
import { Sheet } from "../../ui/Sheet";
import { useMediaQuery } from "../../ui/useMediaQuery";

/** Starts from what needs the user: waiting and running work and results first, then the chats. */
export function InboxShell() {
  const inboxIsDrawer = useMediaQuery("(max-width: 900px)");
  const [inboxOpen, setInboxOpen] = useState(false);
  const close = () => setInboxOpen(false);

  const inbox = (
    <div className="inbox-content">
      <NewChatButton wide onNavigate={close} />
      <div className="inbox-scroll">
        <NeedsYou showEmpty onNavigate={close} />
        <RunningPlans onNavigate={close} />
        <SinceYouLooked onNavigate={close} />
        <SessionsList className="inbox-sessions" onNavigate={close} />
      </div>
      <div className="inbox-foot">
        <PlansButton label="All plans" />
      </div>
    </div>
  );

  return (
    <div className="inbox-shell">
      <header className="inbox-bar">
        {inboxIsDrawer && (
          <Button size="sm" variant="ghost" icon="inbox" aria-haspopup="dialog" onClick={() => setInboxOpen(true)}>
            Inbox
          </Button>
        )}
        <span className="inbox-brand">Agent Fleet</span>
        <MachinesButton />
        <HubModeToggle />
        <span className="flex-1" />
        <LiveViewLink />
        <LogsButton />
        <HelpButton iconOnly />
        <ThemeSwitch />
        <ConfigButton />
      </header>
      <div className="inbox-body">
        {!inboxIsDrawer && (
          <aside className="inbox-rail" aria-label="Inbox">
            {inbox}
          </aside>
        )}
        <main className="inbox-main" aria-label="Conversation">
          <div className="inbox-head">
            <ChatTitle />
            <span className="flex-1" />
            <ContextButton />
          </div>
          <div className="inbox-folder">
            <ProjectFolder />
          </div>
          <ChatSlot />
        </main>
      </div>
      <ChatFill name="composer-tools">
        <PlanModeToggle />
      </ChatFill>
      <Sheet open={inboxIsDrawer && inboxOpen} onClose={close} side="left" width="340px" zIndex={40} label="Inbox">
        {inbox}
      </Sheet>
    </div>
  );
}
