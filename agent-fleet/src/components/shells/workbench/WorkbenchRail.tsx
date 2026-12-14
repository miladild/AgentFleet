"use client";

import { ConfigButton, HelpButton, LogsButton, NeedsYou, NewChatButton, ProjectFolder, SessionsList, ThemeSwitch } from "../../parts";
import { Button } from "../../ui/Button";
import { Icon } from "../../ui/icons";

/**
 * The left pane: what needs the user, the project and the saved sessions. As a drawer it gets `onClose`, which
 * adds its close button; picking a chat or a waiting item closes it too.
 */
export function WorkbenchRail({ onClose }: { onClose?: () => void }) {
  return (
    <div className="wb-rail-content">
      <div className="wb-rail-head">
        <p className="wb-brand">
          <Icon name="brand" size={19} />
          Agent Fleet
        </p>
        {onClose && <Button variant="ghost" size="sm" iconOnly icon="close" aria-label="Close sessions" title="Close sessions" onClick={onClose} />}
      </div>
      <NewChatButton wide className="wb-new-chat" onNavigate={onClose} />
      <NeedsYou className="wb-needs" onNavigate={onClose} />
      <ProjectFolder />
      <SessionsList className="wb-sessions" onNavigate={onClose} />
      <div className="wb-rail-foot">
        <div className="wb-foot-buttons">
          <HelpButton />
          <LogsButton />
          <ConfigButton />
        </div>
        <div className="wb-foot-theme">
          <span>Theme</span>
          <ThemeSwitch />
        </div>
      </div>
    </div>
  );
}
