"use client";

import { useCallback, useState } from "react";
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
import { CommandMenu, useCommandShortcut } from "./CommandMenu";
import { RecentChats } from "./RecentChats";

/**
 * One quiet reading column: sessions in a drawer, the fleet in a status line at the bottom, and every action in a
 * command menu (Ctrl+K, or the button in the top bar).
 */
export function FocusShell() {
  const [sessionsOpen, setSessionsOpen] = useState(false);
  const [commandsOpen, setCommandsOpen] = useState(false);
  const close = () => setSessionsOpen(false);
  const showSessions = () => setSessionsOpen(true);
  const toggleCommands = useCallback(() => setCommandsOpen((open) => !open), []);
  const closeCommands = useCallback(() => setCommandsOpen(false), []);
  useCommandShortcut(toggleCommands);

  return (
    <div className="focus-shell">
      <header className="focus-bar">
        <Button size="sm" variant="ghost" icon="panelLeft" aria-haspopup="dialog" onClick={showSessions}>
          Sessions
        </Button>
        <NewChatButton iconOnly />
        <ChatTitle />
        <span className="flex-1" />
        <span className="focus-hide-narrow">
          <PlansButton />
        </span>
        <span className="focus-hide-mid">
          <ContextButton />
        </span>
        <span className="focus-hide-mid">
          <LiveViewLink />
        </span>
        <Button size="sm" icon="command" className="focus-cmd" aria-haspopup="dialog" aria-label="Search or run a command (Ctrl+K)" title="Search or run a command (Ctrl+K)" onClick={toggleCommands}>
          <span className="focus-cmd-label">Search or run a command</span>
          <kbd className="focus-kbd" aria-hidden="true">
            Ctrl K
          </kbd>
        </Button>
      </header>
      <main className="focus-main" aria-label="Conversation">
        <ChatSlot />
      </main>
      <div className="focus-folder">
        <ProjectFolder />
      </div>
      <footer className="focus-status" aria-label="Fleet status">
        <MachinesButton />
        <span className="focus-sep focus-hide-narrow" aria-hidden="true" />
        <span className="focus-hide-narrow">
          <HubModeToggle />
        </span>
        <span className="focus-hide-narrow">
          <PlanModeToggle />
        </span>
        <span className="flex-1" />
        <NotificationBell />
        <span className="focus-hide-narrow">
          <LogsButton />
        </span>
        <span className="focus-hide-narrow">
          <HelpButton />
        </span>
        <ThemeSwitch />
        <ConfigButton />
      </footer>
      <ChatFill name="home-extra">
        <NeedsYou />
        <RecentChats onShowAll={showSessions} />
      </ChatFill>
      <Sheet open={sessionsOpen} onClose={close} side="left" width="320px" zIndex={40} label="Sessions">
        <div className="focus-drawer">
          <NewChatButton wide onNavigate={close} />
          <SessionsList className="focus-sessions" onNavigate={close} />
        </div>
      </Sheet>
      {commandsOpen && <CommandMenu onClose={closeCommands} />}
    </div>
  );
}
