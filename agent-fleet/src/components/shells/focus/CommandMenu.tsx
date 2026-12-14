"use client";

import { useEffect, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from "react";
import { createPortal } from "react-dom";
import { relativeTime } from "../../chatPage/sessionModel";
import { useHubMode, usePlanMode } from "../../chatPage/fleetToggleStore";
import { useSessions } from "../../chatPage/sessionStore";
import { useLayoutChoice } from "../../layout/useLayout";
import { LAYOUT_CHOICES, type LayoutChoice } from "../../layout/layoutModel";
import { usePlanInbox, waitingPlanCount } from "../../plan/planInboxStore";
import { openPanel, type PanelKind } from "../../panels/panelStore";
import { THEME_CHOICES, type ThemeChoice } from "../../theme/themeModel";
import { useThemeChoice } from "../../theme/useTheme";
import { cx } from "../../ui/cx";
import { useLayer } from "../../ui/useLayer";

type Command = {
  id: string;
  group: string;
  label: string;
  detail?: string;
  run: () => void;
};

const THEME_LABELS: Record<ThemeChoice, string> = { light: "light", dark: "dark", system: "follow the system" };

/** Ctrl+K (Cmd+K on a Mac) toggles the command menu. Mounted by the Focus layout only, so the key means nothing elsewhere. */
export function useCommandShortcut(toggle: () => void) {
  useEffect(() => {
    function onKeyDown(event: KeyboardEvent) {
      if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === "k") {
        event.preventDefault();
        toggle();
      }
    }
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [toggle]);
}

/**
 * Every action of the Focus layout in one searchable list: new chat, the sessions, the panels, the fleet switches,
 * the theme and the layout. A command runs and closes the menu.
 */
export function CommandMenu({ onClose }: { onClose: () => void }) {
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(0);
  const boxRef = useRef<HTMLDivElement>(null);
  useLayer(boxRef, { open: true, onClose });

  const { sessions, activeSessionId, startNewChat, openSession } = useSessions();
  const hub = useHubMode();
  const plan = usePlanMode();
  const [theme, setTheme] = useThemeChoice();
  const [layout, setLayout] = useLayoutChoice();
  const waiting = waitingPlanCount(usePlanInbox().plans);

  const commands = (() => {
    const run = (action: () => void) => () => {
      action();
      onClose();
    };
    const list: Command[] = [
      { id: "new-chat", group: "Chat", label: "New chat", run: run(startNewChat) },
    ];
    if (plan.enabled !== null) {
      list.push({
        id: "plan-mode",
        group: "Chat",
        label: `Turn plan mode ${plan.enabled ? "off" : "on"}`,
        run: run(() => void plan.toggle()),
      });
    }
    if (hub.mode !== null) {
      const next = hub.mode === "aggressive" ? "Conservative (day)" : "Aggressive (night)";
      list.push({ id: "hub-mode", group: "Chat", label: `Hub mode: switch to ${next}`, run: run(() => void hub.setMode(hub.mode === "aggressive" ? "conservative" : "aggressive")) });
    }

    const panels: { kind: PanelKind; label: string; detail?: string }[] = [
      { kind: "plans", label: "Plans", detail: waiting ? `${waiting} waiting` : undefined },
      { kind: "context", label: "Context of this chat" },
      { kind: "config", label: "Config" },
      { kind: "logs", label: "Logs" },
      { kind: "help", label: "Help: how to use Agent Fleet" },
    ];
    for (const panel of panels) list.push({ id: `panel-${panel.kind}`, group: "Panels", label: panel.label, detail: panel.detail, run: run(() => openPanel(panel.kind)) });
    list.push({ id: "live", group: "Panels", label: "Open the Live view", detail: "new tab", run: run(() => window.open("/live", "_blank", "noopener")) });
    list.push({ id: "model-lab", group: "Panels", label: "Open the Model lab", run: run(() => window.location.assign("/model-lab")) });

    for (const choice of THEME_CHOICES) {
      list.push({
        id: `theme-${choice}`,
        group: "Look",
        label: `Theme: ${THEME_LABELS[choice]}`,
        detail: theme === choice ? "current" : undefined,
        run: run(() => setTheme(choice)),
      });
    }
    for (const option of LAYOUT_CHOICES) {
      const current = layout === option.id;
      list.push({
        id: `layout-${option.id}`,
        group: "Look",
        label: `Layout: ${option.label}`,
        detail: current ? "current" : undefined,
        run: run(() => setLayout(option.id as LayoutChoice)),
      });
    }

    for (const session of sessions) {
      list.push({
        id: `session-${session.id}`,
        group: "Sessions",
        label: session.title,
        detail: session.id === activeSessionId ? "open" : relativeTime(session.updatedAtUtc),
        run: run(() => openSession(session.id)),
      });
    }
    return list;
  })();

  const needle = query.trim().toLowerCase();
  const visible = needle ? commands.filter((command) => command.label.toLowerCase().includes(needle)) : commands;
  const current = Math.min(active, Math.max(visible.length - 1, 0));

  function onInputKeyDown(event: ReactKeyboardEvent<HTMLInputElement>) {
    if (event.key === "ArrowDown") {
      event.preventDefault();
      setActive(Math.min(visible.length - 1, current + 1));
    } else if (event.key === "ArrowUp") {
      event.preventDefault();
      setActive(Math.max(0, current - 1));
    } else if (event.key === "Enter" && visible[current]) {
      event.preventDefault();
      visible[current].run();
    }
  }

  // The list is grouped in the order the commands were added; a group heading shows only when it has a match.
  const groups = [...new Set(visible.map((command) => command.group))];
  const listId = "command-menu-list";
  const optionId = (index: number) => `command-menu-option-${index}`;

  return createPortal(
    <>
      <div className="ui-scrim command-menu-scrim" style={{ zIndex: 1300 }} onClick={onClose} />
      <div ref={boxRef} role="dialog" aria-modal="true" aria-label="Command menu" tabIndex={-1} className="command-menu" style={{ zIndex: 1301 }}>
        <div className="command-menu-field">
          <input
            data-autofocus
            className="ui-input command-menu-input"
            role="combobox"
            aria-label="Search or run a command"
            aria-expanded="true"
            aria-controls={listId}
            aria-activedescendant={visible[current] ? optionId(current) : undefined}
            aria-autocomplete="list"
            placeholder="Search or run a command..."
            autoComplete="off"
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setActive(0);
            }}
            onKeyDown={onInputKeyDown}
          />
        </div>
        <div id={listId} role="listbox" aria-label="Commands" className="command-menu-list">
          {visible.length === 0 && <p className="command-menu-empty">No command matches.</p>}
          {groups.map((group) => (
            <div key={group} role="group" aria-label={group}>
              <div className="command-menu-group" aria-hidden="true">
                {group}
              </div>
              {visible.map((command, index) =>
                command.group !== group ? null : (
                  <div
                    key={command.id}
                    id={optionId(index)}
                    role="option"
                    aria-selected={index === current}
                    className={cx("command-menu-item", index === current && "is-active")}
                    onMouseMove={() => setActive(index)}
                    onClick={() => command.run()}
                  >
                    <span className="min-w-0 flex-1 truncate">{command.label}</span>
                    {command.detail && <span className="command-menu-detail">{command.detail}</span>}
                  </div>
                ),
              )}
            </div>
          ))}
        </div>
      </div>
    </>,
    document.body,
  );
}
