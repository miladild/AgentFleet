"use client";

import { useEffect, useState } from "react";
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
  ModelLabLink,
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

/**
 * Starts from what needs the user: waiting and running work and results first, then the chats. The sessions list
 * keeps its search box in view under those lists. Below 900px the inbox is a drawer opened from the bar.
 */
export function InboxShell() {
  const inboxIsDrawer = useMediaQuery("(max-width: 900px)");
  // A narrow bar keeps one row: what it drops moves to the foot of the inbox drawer.
  const barIsNarrow = useMediaQuery("(max-width: 680px)");
  const [inboxOpen, setInboxOpen] = useState(false);
  const close = () => setInboxOpen(false);
  // A drawer closed by widening the window stays closed when the window narrows again.
  useEffect(() => {
    if (!inboxIsDrawer) setInboxOpen(false);
  }, [inboxIsDrawer]);

  // The same column in the side rail and in the drawer; the drawer also gets a close control.
  const inbox = (inDrawer: boolean) => (
    <div className="inbox-content">
      <div className="inbox-top">
        <NewChatButton wide className="inbox-new" onNavigate={close} />
        {inDrawer && <Button variant="ghost" iconOnly icon="close" aria-label="Close the inbox" onClick={close} />}
      </div>
      <div className="inbox-scroll">
        <NeedsYou showEmpty onNavigate={close} />
        <RunningPlans onNavigate={close} />
        <SinceYouLooked onNavigate={close} />
      </div>
      <SessionsList className="inbox-sessions" onNavigate={close} />
      {inDrawer && (
        <div className="inbox-more" role="group" aria-label="More">
          {barIsNarrow && <HubModeToggle />}
          <div className="inbox-more-row">
            <ModelLabLink />
            <LiveViewLink />
            <LogsButton />
            {barIsNarrow && <HelpButton />}
            <span className="flex-1" />
            <ThemeSwitch />
          </div>
        </div>
      )}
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
        {!inboxIsDrawer && <span className="inbox-brand">Agent Fleet</span>}
        <MachinesButton />
        {!barIsNarrow && <HubModeToggle />}
        <span className="flex-1" />
        {/* Below 900px these are also at the foot of the inbox drawer, so the bar keeps to one row. */}
        {!inboxIsDrawer && <ModelLabLink />}
        {!inboxIsDrawer && <LiveViewLink />}
        {!inboxIsDrawer && <LogsButton />}
        {!barIsNarrow && <HelpButton iconOnly />}
        {!inboxIsDrawer && <ThemeSwitch />}
        <ConfigButton iconOnly={barIsNarrow} />
      </header>
      <div className="inbox-body">
        {!inboxIsDrawer && (
          <aside className="inbox-rail" aria-label="Inbox">
            {inbox(false)}
          </aside>
        )}
        <main className="inbox-main" aria-label="Conversation">
          <div className="inbox-head">
            <ChatTitle className="flex-1" />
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
        {inbox(true)}
      </Sheet>
    </div>
  );
}
