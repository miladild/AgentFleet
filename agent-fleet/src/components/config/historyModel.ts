export type HistoryStorage = { bytes: number; contexts: number; chats: number; events: number; oldestActivityUtc: string | null };
export type CleanupItem = { id: string; title: string; lastActivityUtc: string; messageCount: number };
export type CleanupResult = {
  dryRun: boolean;
  olderThanDays: number | null;
  chats: CleanupItem[];
  keptForPlans: number;
  deliveriesTrimmed: number;
  bytesBefore: number;
  bytesAfter: number;
};
export type HistoryStorageResponse = {
  storage: HistoryStorage;
  deleteAfterDays: number;
  keepDeliveriesPerChat: number;
  preview: CleanupResult;
};

export const AUTO_CHOICES: [number, string][] = [
  [0, "Keep everything"],
  [30, "After 30 days"],
  [90, "After 90 days"],
  [180, "After 180 days"],
  [365, "After a year"],
];

export const NOW_CHOICES: [number, string][] = [
  [7, "a week"],
  [30, "30 days"],
  [90, "90 days"],
  [180, "180 days"],
  [365, "a year"],
];

export const PREVIEW_LIMIT = 8;
export const DEFAULT_DELETE_DAYS = 90;
export const DEFAULT_KEEP_COPIES = 30;

export function formatBytes(bytes: number): string {
  if (bytes < 1024 * 1024) return `${Math.max(1, Math.round(bytes / 1024))} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

export function formatDate(iso: string | null): string {
  return iso ? new Date(iso).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" }) : "";
}

export function chatsLabel(count: number): string {
  return `${count} chat${count === 1 ? "" : "s"}`;
}

export function savedAutoDeleteMessage(days: number): string {
  return days > 0 ? `Saved. Chats not used for ${days} days are deleted from now on.` : "Saved. Every chat is kept.";
}

export function cleanupDoneMessage(result: CleanupResult): string {
  return `Deleted ${chatsLabel(result.chats.length)}. The record went from ${formatBytes(result.bytesBefore)} to ${formatBytes(result.bytesAfter)}.`;
}

export function cleanupButtonLabel(count: number, confirming: boolean, deleting: boolean): string {
  if (deleting) return "Deleting...";
  if (confirming) return `Yes, delete ${chatsLabel(count)} for good`;
  return `Delete ${chatsLabel(count)}`;
}
