import type { HistoryStorage } from "@/wire/context";
import { formatBytes, formatDate } from "./historyModel";

export function HistoryStorageSummary({ storage }: { storage: HistoryStorage }) {
  return (
    <div className="flex flex-wrap gap-x-6 gap-y-1 text-xs text-neutral-400 bg-neutral-800/60 border border-neutral-700 rounded-md px-3 py-2">
      <span>
        <span className="text-neutral-200">{formatBytes(storage.bytes)}</span> on disk
      </span>
      <span>
        <span className="text-neutral-200">{storage.chats}</span> chat{storage.chats === 1 ? "" : "s"}
      </span>
      <span>
        <span className="text-neutral-200">{storage.events.toLocaleString()}</span> recorded entries
      </span>
      {storage.oldestActivityUtc && <span>least recently used: {formatDate(storage.oldestActivityUtc)}</span>}
    </div>
  );
}
