"use client";

import { useState } from "react";
import {
  ChatFill,
  ChatSlot,
  ChatTitle,
  ConfigButton,
  ContextButton,
  HelpButton,
  HubModeToggle,
  LiveViewLink,
  LogsButton,
  MachinesButton,
  NeedsYou,
  NewChatButton,
  NotificationBell,
  PlanModeToggle,
  PlansButton,
  ProjectFolder,
  SessionsList,
  ThemeSwitch,
} from "../../parts";
import { Button } from "../../ui/Button";
import { Sheet } from "../../ui/Sheet";

/** One quiet reading column: sessions in a drawer and the fleet in a status line at the bottom. */
export function FocusShell() {
  const [sessionsOpen, setSessionsOpen] = useState(false);
  const close = () => setSessionsOpen(false);

  return (
    <div className="focus-shell">
      <header className="focus-bar">
        <Button size="sm" variant="ghost" icon="panelLeft" aria-haspopup="dialog" onClick={() => setSessionsOpen(true)}>
          Sessions
        </Button>
        <NewChatButton iconOnly />
        <ChatTitle />
        <span className="flex-1" />
        <PlansButton />
        <ContextButton />
        <LiveViewLink />
      </header>
      <main className="focus-main" aria-label="Conversation">
        <ChatSlot />
      </main>
      <div className="focus-folder">
        <ProjectFolder />
      </div>
      <footer className="focus-status" aria-label="Fleet status">
        <MachinesButton />
        <HubModeToggle />
        <PlanModeToggle />
        <span className="flex-1" />
        <NotificationBell />
        <LogsButton />
        <HelpButton />
        <ThemeSwitch />
        <ConfigButton />
      </footer>
      <ChatFill name="home-extra">
        <NeedsYou />
      </ChatFill>
      <Sheet open={sessionsOpen} onClose={close} side="left" width="320px" zIndex={40} label="Sessions">
        <div className="focus-drawer">
          <NewChatButton wide onNavigate={close} />
          <SessionsList className="focus-sessions" onNavigate={close} />
        </div>
      </Sheet>
    </div>
  );
}
