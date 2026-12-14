import type { DatasetCreateRequest, DatasetExample } from "@/wire/modelLab";

/*
  The dataset rules that do not need the screen: which examples a save keeps, the warning for a small set, the name rule,
  the paging of the example list, and the body of a save. The server applies the same rules again; this keeps the page honest.
*/

/** Under this many examples the page warns that the model may change very little or overfit. */
export const SMALL_DATASET = 50;

/** The longest dataset name, in characters. */
export const DATASET_NAME_MAX = 60;

/** The largest file the lab reads: the same 20 MB the backend accepts. */
export const MAX_FILE_BYTES = 20 * 1024 * 1024;

/** How many examples the review shows on one page. */
export const PAGE_SIZE = 10;

/** The plain statement of where chat text comes from. */
export const CHAT_SOURCE_NOTE =
  "Nothing from a chat is used unless you pick it. Plan records hold no prompts or replies, so the chats a plan ran in are the only plan data a dataset can use, and they are used only when picked here.";

/** The line under the save button about what is saved. */
export const SAVE_NOTE = "Examples you remove and flagged examples you leave out are not saved.";

/** What the page says for a flagged example. */
export const FLAG_NOTE = "This text looks like a key, token or password, so it is left out unless you include it.";

/** The state of the review: which examples the user removed, and which flagged ones the user chose to include, by index. */
export type ReviewState = { removed: number[]; included: number[] };

/** Whether an example carries a flag. */
export function isFlagged(example: Pick<DatasetExample, "flags">): boolean {
  return example.flags.length > 0;
}

/**
 * Whether a save keeps an example: it is not removed, and a flagged one is kept only when the user included it.
 */
export function isKept(example: Pick<DatasetExample, "index" | "flags">, review: ReviewState): boolean {
  if (review.removed.includes(example.index)) return false;
  if (isFlagged(example)) return review.included.includes(example.index);
  return true;
}

/** How many examples a save would keep. */
export function keptCount(examples: Pick<DatasetExample, "index" | "flags">[], review: ReviewState): number {
  return examples.filter((example) => isKept(example, review)).length;
}

/** The warning under the count when the set is small, or null when it is large enough. */
export function smallSetWarning(count: number): string | null {
  if (count >= SMALL_DATASET) return null;
  return `Only ${count} example${count === 1 ? "" : "s"}. Under ${SMALL_DATASET} examples often change a model very little, or change it only for these few prompts. Add more chats or lines before you train on it.`;
}

/** The problem with a dataset name, or null when it is valid. The name is trimmed first. */
export function nameProblem(name: string): string | null {
  const trimmed = name.trim();
  if (trimmed.length === 0) return "Enter a name.";
  if (trimmed.length > DATASET_NAME_MAX) return `The name is longer than ${DATASET_NAME_MAX} characters.`;
  return null;
}

/** Whether a preview can run: a file with text in it, or at least one chat picked. */
export function canPreview(fileText: string | null, chatIds: string[]): boolean {
  return (fileText !== null && fileText.trim().length > 0) || chatIds.length > 0;
}

/** Whether the save button is enabled: a preview with no problems, something kept, and a valid name. */
export function canSave(input: { hasPreview: boolean; errorCount: number; kept: number; name: string; saving: boolean }): boolean {
  return input.hasPreview && input.errorCount === 0 && input.kept > 0 && nameProblem(input.name) === null && !input.saving;
}

/** Adds or removes a chat id from the picked list, keeping the order and never repeating an id. */
export function toggleChat(picked: string[], id: string, on: boolean): string[] {
  if (on) return picked.includes(id) ? picked : [...picked, id];
  return picked.filter((entry) => entry !== id);
}

/** The number of pages for a list, at least one. */
export function pageCount(total: number, pageSize = PAGE_SIZE): number {
  return Math.max(1, Math.ceil(total / pageSize));
}

/** The page of a list, with the page number clamped to the pages that exist. */
export function pageOf<T>(items: T[], page: number, pageSize = PAGE_SIZE): { page: number; pages: number; items: T[] } {
  const pages = pageCount(items.length, pageSize);
  const current = Math.min(Math.max(1, page), pages);
  return { page: current, pages, items: items.slice((current - 1) * pageSize, current * pageSize) };
}

/** Where an example came from, in words. */
export function sourceText(example: Pick<DatasetExample, "source" | "chatTitle">): string {
  if (example.source === "chat") return `From chat "${example.chatTitle ?? "Untitled"}"`;
  return "From the file";
}

/**
 * The body of a save. The removed examples go in `excluded` and the flagged ones the user included in `includeFlagged`, both
 * sorted, so the same input and the same choices always give the same body.
 */
export function buildSaveRequest(input: { name: string; jsonl: string | null; chatIds: string[]; review: ReviewState }): DatasetCreateRequest {
  return {
    name: input.name.trim(),
    jsonl: input.jsonl,
    chatIds: input.chatIds,
    excluded: [...new Set(input.review.removed)].sort((a, b) => a - b),
    includeFlagged: [...new Set(input.review.included)].sort((a, b) => a - b),
  };
}
