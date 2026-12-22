"use client";

import { useState } from "react";
import type { FleetStatus } from "@/wire/live";
import { sendJson } from "../shared/apiClient";
import { BACKEND_UNREACHABLE, type Notice } from "../shared/messages";
import { Button, cx } from "../ui";
import {
  engineStartPath,
  offersEngineStart,
  showsNote,
  START_ENGINE_LABEL,
  startAnswerNote,
  STARTING_ENGINE_TEXT,
} from "./engineStartModel";
import { refreshFleetStatus } from "./fleetStatusStore";

type Node = FleetStatus["nodes"][number];

/**
 * Starts the engine of one machine the backend can start (Junie Local on this computer) when the owner presses the button, and
 * says how it went. The fleet never starts an engine by itself. The button shows while the health check finds nothing listening
 * at the machine's address. The part is mounted for every machine the backend can start, so a start that is under way keeps its
 * state while the machine's status changes under it. The request carries nothing but the machine's name, in its path.
 */
export function StartEngineButton({ node }: { node: Node }) {
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<Notice | null>(null);
  const offered = offersEngineStart(node);
  const shownNote = showsNote(note, offered) ? note : null;

  async function start() {
    setBusy(true);
    setNote(null);
    try {
      const response = await sendJson(engineStartPath(node.name), "POST");
      const body: unknown = await response.json().catch(() => null);
      setNote(startAnswerNote(response.status, body));
    } catch {
      setNote({ text: BACKEND_UNREACHABLE, error: true });
    } finally {
      setBusy(false);
      void refreshFleetStatus();
    }
  }

  if (!busy && !offered && shownNote === null) return null;
  return (
    <div className="fleet-machine-start">
      {(busy || offered) && (
        <Button
          size="sm"
          disabled={busy}
          aria-label={`${START_ENGINE_LABEL} on ${node.name}`}
          onClick={() => {
            void start();
          }}
        >
          {START_ENGINE_LABEL}
        </Button>
      )}
      {busy && (
        <p className="fleet-machine-note" role="status">
          {STARTING_ENGINE_TEXT}
        </p>
      )}
      {shownNote && (
        <p className={cx("fleet-machine-note", shownNote.error && "fleet-machine-note-error")} role="status">
          {shownNote.text}
        </p>
      )}
    </div>
  );
}
