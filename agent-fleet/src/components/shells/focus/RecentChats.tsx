"use client";

import { relativeTime } from "../../chatPage/sessionModel";
import { useSessions } from "../../chatPage/sessionStore";
import { Button } from "../../ui/Button";

/**
 * The start screen's short list of the latest chats, so a chat can be picked up without opening the sessions drawer.
 * `onShowAll` opens that drawer.
 */
export function RecentChats({ onShowAll }: { onShowAll: () => void }) {
  const { sessions, openSession } = useSessions();
  if (sessions.length === 0) return null;
  const recent = sessions.slice(0, 3);

  return (
    <section className="focus-recent" aria-labelledby="focus-recent-title">
      <h2 id="focus-recent-title" className="focus-recent-title">
        Pick up where you left off
      </h2>
      <ul className="focus-recent-list">
        {recent.map((session) => (
          <li key={session.id}>
            <button type="button" onClick={() => openSession(session.id)}>
              <span className="min-w-0 flex-1 truncate">{session.title}</span>
              <span className="focus-recent-time">{relativeTime(session.updatedAtUtc)}</span>
            </button>
          </li>
        ))}
      </ul>
      {/* Not named "Sessions": that would match the top bar's button of the same name. */}
      <Button variant="ghost" size="sm" className="focus-recent-all" onClick={onShowAll}>
        All {sessions.length} chats
      </Button>
    </section>
  );
}
