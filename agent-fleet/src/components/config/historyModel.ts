/** Sizes and counts of the saved chat history, shown in the Config panel. The oldest activity time is null when nothing is recorded. */
export type HistoryStorage = { bytes: number; contexts: number; chats: number; events: number; oldestActivityUtc: string | null };
type CleanupItem = { id: string; title: string; lastActivityUtc: string; messageCount: number };
/** What a history cleanup deletes, or would delete when it is a dry run. The preview and the real run share this shape so the panel shows both the same way. */
export type CleanupResult = {
  dryRun: boolean;
  olderThanDays: number | null;
  chats: CleanupItem[];
  keptForPlans: number;
  deliveriesTrimmed: number;
  bytesBefore: number;
  bytesAfter: number;
};
/** The history summary the Config panel loads: current storage, the auto-delete and copy settings, and a dry-run preview of the next cleanup. */
export type HistoryStorageResponse = {
  storage: HistoryStorage;
  deleteAfterDays: number;
  keepDeliveriesPerChat: number;
  preview: CleanupResult;
};

/** The auto-delete options offered in the Config panel, as day counts with their labels; 0 keeps every chat. */
export const AUTO_CHOICES: [number, string][] = [
  [0, "Keep everything"],
  [30, "After 30 days"],
  [90, "After 90 days"],
  [180, "After 180 days"],
  [365, "After a year"],
];

/** The one-off cleanup options, as day counts with the labels shown beside the delete control. */
export const NOW_CHOICES: [number, string][] = [
  [7, "a week"],
  [30, "30 days"],
  [90, "90 days"],
  [180, "180 days"],
  [365, "a year"],
];

/** The number of chats a cleanup preview lists by name. */
export const PREVIEW_LIMIT = 8;
/** The auto-delete age, in days, that a new setting starts with. */
export const DEFAULT_DELETE_DAYS = 90;
/** The number of delivered copies of a chat's context kept by default, matching the keep-deliveries setting. */
export const DEFAULT_KEEP_COPIES = 30;

/** Formats a byte count for display: whole kilobytes below a megabyte, and megabytes with one decimal above. */
export function formatBytes(bytes: number): string {
  if (bytes < 1024 * 1024) return `${Math.max(1, Math.round(bytes / 1024))} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

/** Formats an ISO timestamp as a short local date, or an empty string when there is none. */
export function formatDate(iso: string | null): string {
  return iso ? new Date(iso).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" }) : "";
}

/** Returns the count followed by "chat" or "chats", singular only for exactly one. */
export function chatsLabel(count: number): string {
  return `${count} chat${count === 1 ? "" : "s"}`;
}

/** The confirmation shown after saving the auto-delete setting; zero days means every chat is kept. */
export function savedAutoDeleteMessage(days: number): string {
  return days > 0 ? `Saved. Chats not used for ${days} days are deleted from now on.` : "Saved. Every chat is kept.";
}

/** The message shown after a cleanup, with the number of chats deleted and the record size before and after. */
export function cleanupDoneMessage(result: CleanupResult): string {
  return `Deleted ${chatsLabel(result.chats.length)}. The record went from ${formatBytes(result.bytesBefore)} to ${formatBytes(result.bytesAfter)}.`;
}

/** The cleanup button's label, which asks for a second click before the deletion is final. */
export function cleanupButtonLabel(count: number, confirming: boolean, deleting: boolean): string {
  if (deleting) return "Deleting...";
  if (confirming) return `Yes, delete ${chatsLabel(count)} for good`;
  return `Delete ${chatsLabel(count)}`;
}
