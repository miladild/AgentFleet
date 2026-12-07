import type { CleanupResult } from "@/wire/context";
import { formatDate, PREVIEW_LIMIT } from "./historyModel";

/** The chats a cleanup would delete now (the first few), and the old chats kept because a plan still uses them. */
export function CleanupPreview({ preview }: { preview: CleanupResult }) {
  const shown = preview.chats.slice(0, PREVIEW_LIMIT);
  return (
    <>
      {preview.chats.length === 0 ? (
        <p className="text-[11px] text-neutral-500">No chat is that old.</p>
      ) : (
        <div className="space-y-1">
          <p className="text-[11px] text-neutral-400">
            {preview.chats.length} chat{preview.chats.length === 1 ? "" : "s"} would be deleted:
          </p>
          <ul className="text-[11px] text-neutral-500 space-y-0.5">
            {shown.map((chat) => (
              <li key={chat.id} className="flex gap-2">
                <span className="truncate text-neutral-300">{chat.title || "(untitled)"}</span>
                <span className="shrink-0">last used {formatDate(chat.lastActivityUtc)}</span>
              </li>
            ))}
            {preview.chats.length > shown.length && <li>and {preview.chats.length - shown.length} more</li>}
          </ul>
        </div>
      )}
      {preview.keptForPlans > 0 && (
        <p className="text-[11px] text-neutral-500">
          {preview.keptForPlans} old chat{preview.keptForPlans === 1 ? " is" : "s are"} kept because a plan still runs or
          waits in {preview.keptForPlans === 1 ? "it" : "them"}.
        </p>
      )}
    </>
  );
}
