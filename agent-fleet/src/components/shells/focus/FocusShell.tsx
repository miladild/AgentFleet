"use client";

import { useCallback, useState } from "react";
import { createPortal } from "react-dom";
import { useChatOutlet } from "../../chat/outlets";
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
  ModelLabLink,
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
import { useMediaQuery } from "../../ui/useMediaQuery";
import { CommandMenu, useCommandShortcut } from "./CommandMenu";
import { RecentChats } from "./RecentChats";

// The project folder's own box. It moves between the start screen and the place under the message box, never
// remounted, so a half-typed folder survives the move and its check on the hub is not run again.
let folderBox: HTMLDivElement | null = null;
function folderNode(): HTMLDivElement {
  folderBox ??= document.createElement("div");
  return folderBox;
}
function placeFolder(place: HTMLDivElement | null) {
  if (place) place.appendChild(folderNode());
}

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
  // While the chat is empty the folder is part of the start screen, so it scrolls in order with it instead of lying
  // under the message box.
  const onStartScreen = useChatOutlet("home-extra") !== null;
  const narrow = useMediaQuery("(max-width: 420px)");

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
          <ModelLabLink />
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
      {!onStartScreen && <div ref={placeFolder} className="focus-folder" />}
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
        <span className="focus-hide-wide">
          <LogsButton />
        </span>
        <span className="focus-hide-wide">
          <HelpButton />
        </span>
        <span className="focus-hide-theme">
          <ThemeSwitch />
        </span>
        <ConfigButton iconOnly={narrow} />
      </footer>
      {createPortal(<ProjectFolder />, folderNode())}
      <ChatFill name="home-extra">
        <div ref={placeFolder} className="focus-home-folder" />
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
