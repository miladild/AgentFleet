"use client";

import { useEffect, useState } from "react";
import { ChatFill, ChatSlot, ChatTitle, LiveViewLink, ModelLabLink, NotificationBell, PlanModeToggle } from "../../parts";
import { Button } from "../../ui/Button";
import { cx } from "../../ui/cx";
import { Sheet } from "../../ui/Sheet";
import { useMediaQuery } from "../../ui/useMediaQuery";
import { FleetPanelButton } from "./FleetPanelButton";
import { WorkbenchRail } from "./WorkbenchRail";
import { WorkbenchSide } from "./WorkbenchSide";

/** Puts the cursor in the message box, past the sessions pane. */
function focusMessageBox() {
  document.querySelector<HTMLTextAreaElement>(".wb-center textarea")?.focus();
}

/**
 * Three panes, each kind of thing with a fixed home: what needs the user, the project and the sessions on the left,
 * the chat in the middle, the fleet on the right. In narrower windows the side panes become drawers.
 */
export function WorkbenchShell() {
  const sideIsDrawer = useMediaQuery("(max-width: 1180px)");
  const railIsDrawer = useMediaQuery("(max-width: 760px)");
  const liveIconOnly = useMediaQuery("(max-width: 380px)");
  const [railOpen, setRailOpen] = useState(false);
  const [sideOpen, setSideOpen] = useState(false);
  // In a wide window the fleet pane can be put away to give the chat its room.
  const [sideHidden, setSideHidden] = useState(false);
  const closeRail = () => setRailOpen(false);
  const closeSide = () => setSideOpen(false);
  const sideShown = sideIsDrawer ? sideOpen : !sideHidden;
  // A drawer that a wider window put away stays closed when the window narrows again, rather than coming back over
  // the chat and taking the keyboard.
  useEffect(() => {
    if (!railIsDrawer) setRailOpen(false);
  }, [railIsDrawer]);
  useEffect(() => {
    if (!sideIsDrawer) setSideOpen(false);
  }, [sideIsDrawer]);

  return (
    <div className={cx("wb", !sideShown && "wb-no-side")}>
      <button type="button" className="wb-skip" onClick={focusMessageBox}>
        Skip to the message box
      </button>
      {!railIsDrawer && (
        <aside className="wb-rail" aria-label="Sessions">
          <WorkbenchRail />
        </aside>
      )}
      <main className="wb-center" aria-label="Conversation">
        <header className="wb-bar">
          {railIsDrawer && <Button variant="ghost" iconOnly icon="panelLeft" aria-label="Sessions" title="Sessions" onClick={() => setRailOpen(true)} />}
          <ChatTitle />
          <span className="flex-1" />
          <NotificationBell />
          <ModelLabLink iconOnly={liveIconOnly} />
          <LiveViewLink iconOnly={liveIconOnly} />
          <FleetPanelButton shown={sideShown} onClick={() => (sideIsDrawer ? setSideOpen(true) : setSideHidden(!sideHidden))} />
        </header>
        <ChatSlot />
      </main>
      {!sideIsDrawer && !sideHidden && (
        <aside className="wb-side" aria-label="Fleet panel">
          <WorkbenchSide />
        </aside>
      )}
      <ChatFill name="composer-tools">
        <PlanModeToggle />
      </ChatFill>
      {/* The panels a drawer's buttons open lie over it: they stack higher. */}
      <Sheet open={railIsDrawer && railOpen} onClose={closeRail} side="left" width="300px" zIndex={40} label="Sessions" className="wb-drawer">
        <WorkbenchRail onClose={closeRail} />
      </Sheet>
      <Sheet open={sideIsDrawer && sideOpen} onClose={closeSide} width="320px" zIndex={40} label="Fleet panel" className="wb-drawer">
        <WorkbenchSide onClose={closeSide} />
      </Sheet>
    </div>
  );
}
