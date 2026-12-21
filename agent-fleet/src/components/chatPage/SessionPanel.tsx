"use client";

import { useState } from "react";
import { filterSessions } from "./sessionModel";
import { SessionRow } from "./SessionRow";
import { useSessions } from "./sessionStore";
import { cx } from "../ui/cx";

/**
 * The sessions list: a search box, and open and delete for each saved session. It fills the height it is given and
 * scrolls inside it. `onNavigate` runs after a session is picked, so a drawer can close.
 */
export function SessionsList({ className, onNavigate }: { className?: string; onNavigate?: () => void }) {
  const [search, setSearch] = useState("");
  const { sessions, activeSessionId, openingId, livePlans, openSession, deleteSession } = useSessions();
  const filtered = filterSessions(sessions, search);

  return (
    <div className={cx("fleet-sessions", className)}>
      <h2 className="ui-heading">Sessions</h2>
      <input
        type="text"
        value={search}
        onChange={(e) => setSearch(e.target.value)}
        placeholder="Search sessions..."
        aria-label="Search sessions"
        className="ui-input"
      />

      <div className="fleet-sessions-scroll">
        {filtered.length === 0 ? (
          <p className="fleet-sessions-empty">{sessions.length === 0 ? "No sessions yet." : "No session matches."}</p>
        ) : (
          <ul className="sess-list">
            {filtered.map((session) => (
              <SessionRow
                key={session.id}
                session={session}
                active={session.id === (openingId ?? activeSessionId)}
                opening={session.id === openingId}
                livePlan={livePlans[session.id]}
                onOpen={() => {
                  openSession(session.id);
                  onNavigate?.();
                }}
                onDelete={() => deleteSession(session.id)}
              />
            ))}
          </ul>
        )}
      </div>
    </div>
  );
}
