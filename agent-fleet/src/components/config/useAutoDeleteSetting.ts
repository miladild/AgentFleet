import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import { savedAutoDeleteMessage } from "./historyModel";

type AutoDeleteOptions = {
  setError: (message: string | null) => void;
  onSaved: (days: number, message: string) => void;
};

/** Saves how long chats are kept before they are deleted automatically. */
export function useAutoDeleteSetting({ setError, onSaved }: AutoDeleteOptions) {
  const [savingAuto, setSavingAuto] = useState(false);

  async function saveAuto(value: number) {
    setSavingAuto(true);
    try {
      const res = await sendJson("/api/fleet-config", "PUT", { history: { deleteAfterDays: value } });
      const data = await res.json();
      if (!res.ok) {
        setError(data.error ?? "Save failed.");
        return;
      }
      onSaved(data.history?.deleteAfterDays ?? value, savedAutoDeleteMessage(value));
    } catch {
      setError(BACKEND_UNREACHABLE);
    } finally {
      setSavingAuto(false);
    }
  }

  return { savingAuto, saveAuto };
}
