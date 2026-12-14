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
  MachinesList,
  NeedsYou,
  NewChatButton,
  NotificationBell,
  openConfig,
  PlanModeToggle,
  PlansButton,
  ProjectFolder,
  RecentActivity,
  SessionsList,
  ThemeSwitch,
} from "../../parts";
import { Button } from "../../ui/Button";
import { Sheet } from "../../ui/Sheet";
import { useMediaQuery } from "../../ui/useMediaQuery";

/**
 * Three panes, each kind of thing with a fixed home: what needs the user, the project and the sessions on the left,
 * the chat in the middle, the fleet on the right. In narrower windows the side panes become drawers.
 */
export function WorkbenchShell() {
  const sideIsDrawer = useMediaQuery("(max-width: 1180px)");
  const railIsDrawer = useMediaQuery("(max-width: 760px)");
  const [railOpen, setRailOpen] = useState(false);
  const [sideOpen, setSideOpen] = useState(false);
  const closeRail = () => setRailOpen(false);

  const rail = (
    <div className="wb-rail-content">
      <p className="wb-brand">Agent Fleet</p>
      <NewChatButton wide onNavigate={closeRail} />
      <NeedsYou onNavigate={closeRail} />
      <ProjectFolder />
      <SessionsList className="wb-sessions" onNavigate={closeRail} />
      <div className="wb-rail-foot">
        <HelpButton />
        <LogsButton />
        <ConfigButton />
        <ThemeSwitch className="ml-auto" />
      </div>
    </div>
  );

  const side = (
    <div className="wb-side-content">
      <HubModeToggle />
      <MachinesList />
      <Button size="sm" icon="server" className="self-start" onClick={() => openConfig("machines")}>
        Machine settings
      </Button>
      <div className="flex gap-2">
        <PlansButton variant="default" />
        <ContextButton variant="default" />
      </div>
      <RecentActivity />
    </div>
  );

  return (
    <div className="wb">
      {!railIsDrawer && (
        <aside className="wb-rail" aria-label="Sessions">
          {rail}
        </aside>
      )}
      <main className="wb-center" aria-label="Conversation">
        <header className="wb-bar">
          {railIsDrawer && <Button variant="ghost" iconOnly icon="panelLeft" aria-label="Sessions" title="Sessions" onClick={() => setRailOpen(true)} />}
          <ChatTitle />
          <span className="flex-1" />
          <NotificationBell />
          <LiveViewLink iconOnly={railIsDrawer} />
          {sideIsDrawer && <Button variant="ghost" iconOnly icon="panelRight" aria-label="Fleet panel" title="Machines, hub mode, plans and context" onClick={() => setSideOpen(true)} />}
        </header>
        <ChatSlot />
      </main>
      {!sideIsDrawer && (
        <aside className="wb-side" aria-label="Fleet panel">
          {side}
        </aside>
      )}
      <ChatFill name="composer-tools">
        <PlanModeToggle />
      </ChatFill>
      {/* The panels a drawer's buttons open lie over it: they stack higher. */}
      <Sheet open={railIsDrawer && railOpen} onClose={closeRail} side="left" width="300px" zIndex={40} label="Sessions">
        {rail}
      </Sheet>
      <Sheet open={sideIsDrawer && sideOpen} onClose={() => setSideOpen(false)} width="320px" zIndex={40} label="Fleet panel">
        {side}
      </Sheet>
    </div>
  );
}
