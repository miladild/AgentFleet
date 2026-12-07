import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import type { CleanupResult } from "@/wire/context";
import { cleanupDoneMessage } from "./historyModel";

type CleanupOptions = {
  days: number;
  load: (olderThanDays: number) => Promise<void>;
  setError: (message: string | null) => void;
};

/** The delete-now flow: a confirming click, then the cleanup, then a reload of the record. */
export function useHistoryCleanup({ days, load, setError }: CleanupOptions) {
  const [confirming, setConfirming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [done, setDone] = useState<string | null>(null);

  async function deleteNow() {
    setDeleting(true);
    setDone(null);
    try {
      const res = await sendJson("/api/contexts/cleanup", "POST", { olderThanDays: days });
      const data = await res.json();
      if (!res.ok) {
        setError(data.error ?? "The cleanup failed.");
        return;
      }
      setDone(cleanupDoneMessage(data as CleanupResult));
      await load(days);
    } catch {
      setError(BACKEND_UNREACHABLE);
    } finally {
      setDeleting(false);
      setConfirming(false);
    }
  }

  return { confirming, setConfirming, deleting, done, deleteNow };
}
