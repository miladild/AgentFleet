"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import type { BenchImport } from "@/wire/models";
import { pluralize } from "./modelsPresentation";
import { readJson, type Message } from "./modelsTabShared";
import { sendJson } from "../shared/apiClient";

/** Removes one imported batch after it is confirmed, then reloads the counts. */
export function useRemoveImport(load: () => Promise<void>) {
  const [confirming, setConfirming] = useState<string | null>(null);
  const [removing, setRemoving] = useState<string | null>(null);
  const [removeMessage, setRemoveMessage] = useState<Message | null>(null);

  async function removeImport(item: BenchImport) {
    setRemoving(item.importId);
    setRemoveMessage(null);
    try {
      const response = await sendJson(`/api/lab/results/${encodeURIComponent(item.importId)}`, "DELETE");
      const answer = await readJson<{ removed?: number }>(response);
      const removed = answer?.removed;
      if (response.status === 404) {
        setRemoveMessage({ text: "That import is already gone.", error: true });
      } else if (!response.ok || typeof removed !== "number") {
        setRemoveMessage({ text: "The import could not be removed.", error: true });
      } else {
        setRemoveMessage({ text: `Removed ${pluralize(removed, "run")}.`, error: false });
      }
      await load();
    } catch {
      setRemoveMessage({ text: BACKEND_UNREACHABLE, error: true });
    } finally {
      setRemoving(null);
      setConfirming(null);
    }
  }

  return { confirming, setConfirming, removing, removeMessage, removeImport };
}
