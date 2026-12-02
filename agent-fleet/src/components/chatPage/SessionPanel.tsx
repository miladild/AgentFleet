"use client";

import { useState } from "react";
import { useAgent, UseAgentUpdate } from "@copilotkit/react-core/v2";
import { filterSessions } from "./sessionModel";
import { SessionRow } from "./SessionRow";
import { useChatSession } from "./useChatSession";
import { useLivePlans } from "./useLivePlans";

/** The sessions list in the sidebar: a search box, a new-chat button, and open and delete for each saved session. */
export function SessionPanel() {
  const { agent, isReady } = useAgent({ updates: [UseAgentUpdate.OnMessagesChanged] });
  const [search, setSearch] = useState("");
  const livePlans = useLivePlans();
  const { sessions, activeSessionId, startNewChat, openSession, deleteSession } = useChatSession(agent, isReady);
  const filtered = filterSessions(sessions, search);

  return (
    <div className="space-y-2">
      <div className="flex items-center justify-between">
        <h2 className="text-xs uppercase tracking-wide text-neutral-500">Sessions</h2>
        <button
          type="button"
          onClick={startNewChat}
          className="text-xs px-2 py-1 rounded bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
        >
          New chat
        </button>
      </div>

      <input
        type="text"
        value={search}
        onChange={(e) => setSearch(e.target.value)}
        placeholder="Search sessions..."
        className="w-full text-sm px-3 py-1.5 rounded-md bg-neutral-900 border border-neutral-800 text-neutral-200 placeholder:text-neutral-600 focus:outline-none focus:border-neutral-600"
      />

      <div className="space-y-1 max-h-48 overflow-y-auto">
        {filtered.length === 0 ? (
          <p className="text-sm text-neutral-600">No sessions yet.</p>
        ) : (
          filtered.map((session) => (
            <SessionRow
              key={session.id}
              session={session}
              active={session.id === activeSessionId}
              livePlan={livePlans[session.id]}
              onOpen={() => openSession(session.id)}
              onDelete={(event) => deleteSession(session.id, event)}
            />
          ))
        )}
      </div>
    </div>
  );
}
