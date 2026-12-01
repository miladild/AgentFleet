"use client";

import { useEffect, useState } from "react";
import { AutoDeleteField } from "./AutoDeleteField";
import { CleanupButtons } from "./CleanupButtons";
import { CleanupPreview } from "./CleanupPreview";
import { DEFAULT_DELETE_DAYS, DEFAULT_KEEP_COPIES, NOW_CHOICES } from "./historyModel";
import { HistoryStorageSummary } from "./HistoryStorageSummary";
import { useAutoDeleteSetting } from "./useAutoDeleteSetting";
import { useHistoryCleanup } from "./useHistoryCleanup";
import { useHistoryStorage } from "./useHistoryStorage";

/** How much the durable record holds, how long it keeps chats, and deleting old ones now. */
export function HistorySettings({
  deleteAfterDays,
  onSaved,
}: {
  deleteAfterDays: number;
  onSaved: (days: number, message: string) => void;
}) {
  const [days, setDays] = useState(deleteAfterDays > 0 ? deleteAfterDays : DEFAULT_DELETE_DAYS);
  const { info, error, setError, load } = useHistoryStorage();
  const { confirming, setConfirming, deleting, done, deleteNow } = useHistoryCleanup({ days, load, setError });
  const { savingAuto, saveAuto } = useAutoDeleteSetting({ setError, onSaved });

  useEffect(() => {
    setConfirming(false);
    load(days);
  }, [days, load, setConfirming]);

  const preview = info?.preview;

  return (
    <div className="space-y-5">
      <p className="text-xs text-neutral-500">
        The fleet keeps a record of every chat on this machine: the messages, each tool call and its result (including file
        contents the assistant read), pinned decisions, and what each model was handed. It is what lets work continue on another
        machine or after a restart. It never leaves this machine; deleting a chat removes it from the file.
      </p>

      {error && <p className="text-xs text-red-300">{error}</p>}

      {info && <HistoryStorageSummary storage={info.storage} />}

      <AutoDeleteField
        value={deleteAfterDays}
        saving={savingAuto}
        keepCopies={info?.keepDeliveriesPerChat ?? DEFAULT_KEEP_COPIES}
        onSelect={saveAuto}
      />

      <div className="space-y-2 border border-neutral-700 rounded-md p-3">
        <div className="flex flex-wrap items-center gap-2 text-xs text-neutral-300">
          <span>Delete chats not used for</span>
          <select
            aria-label="Not used for"
            value={days}
            onChange={(e) => setDays(Number(e.target.value))}
            className="text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200"
          >
            {NOW_CHOICES.map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </div>

        {preview && (
          <>
            <CleanupPreview preview={preview} />
            {preview.chats.length > 0 && (
              <CleanupButtons
                count={preview.chats.length}
                confirming={confirming}
                deleting={deleting}
                onPress={() => (confirming ? deleteNow() : setConfirming(true))}
                onCancel={() => setConfirming(false)}
              />
            )}
          </>
        )}
        {done && <p className="text-[11px] text-emerald-300">{done}</p>}
        <p className="text-[11px] text-neutral-600">
          To keep a copy of a chat first, open it, then use Export JSON in its Context panel.
        </p>
      </div>
    </div>
  );
}
