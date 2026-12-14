import type { useAgent } from "@copilotkit/react-core/v2";
import type { SessionSummary } from "@/wire/session";

/** The agent handle that the chat hook returns, typed from the library so it follows the library's version. */
export type ChatAgent = ReturnType<typeof useAgent>["agent"];

/** A plan that is live for a chat session, with the fields the session list needs to link to it. */
export type PlanLink = { planId: string; title: string; status: string };

/** The text of a session's plan link: "live" only while the plan runs, a calm "view" for a finished or stopped one. */
export function planLinkLabel(status: string): string {
  return status === "running" ? "◉ live" : "◉ view";
}

/** The local storage key that remembers which saved chat is open, so a page reload can resume it. */
export const ACTIVE_SESSION_KEY = "fleet-active-session";
const RESUME_WITHIN_MS = 12 * 60 * 60 * 1000;
/** How long the chat waits after the last change before it saves the session, so typing does not save on every key. */
export const AUTOSAVE_DEBOUNCE_MS = 800;
/** How long a deleted session can be brought back with Undo before the delete is sent to the backend. */
export const UNDO_WINDOW_MS = 5000;

const TITLE_LENGTH = 42;
const DELETED_TITLE_LENGTH = 32;

/** The first user message, collapsed to one line and cut to a short title. */
export function deriveTitle(messages: readonly unknown[]): string {
  const firstUser = messages.find(
    (m): m is { role: string; content: unknown } =>
      typeof m === "object" && m !== null && (m as { role?: unknown }).role === "user",
  );
  if (!firstUser) return "Untitled";

  let text = "";
  const content = firstUser.content;
  if (typeof content === "string") {
    text = content;
  } else if (Array.isArray(content)) {
    const textPart = content.find(
      (part): part is { type: string; text: string } =>
        typeof part === "object" && part !== null && (part as { type?: unknown }).type === "text",
    );
    text = textPart?.text ?? "";
  }

  text = text.trim().replace(/\s+/g, " ");
  if (!text) return "Untitled";
  return text.length > TITLE_LENGTH ? `${text.slice(0, TITLE_LENGTH).trimEnd()}…` : text;
}

/** Formats a timestamp as a short age such as "now", "5m", "3h" or "2d", so the session list stays compact. */
export function relativeTime(iso: string, now: number = Date.now()): string {
  const mins = Math.floor((now - new Date(iso).getTime()) / 60000);
  if (mins < 1) return "now";
  if (mins < 60) return `${mins}m`;
  const hours = Math.floor(mins / 60);
  if (hours < 24) return `${hours}h`;
  return `${Math.floor(hours / 24)}d`;
}

/** A conversation last used more than twelve hours ago is not resumed on page load. */
export function isStaleSession(updatedAtUtc: string | undefined, now: number): boolean {
  return updatedAtUtc ? now - Date.parse(updatedAtUtc) > RESUME_WITHIN_MS : false;
}

/** Keeps the sessions whose title contains the search text, ignoring case; a blank search keeps them all. */
export function filterSessions(sessions: SessionSummary[], search: string): SessionSummary[] {
  const query = search.trim().toLowerCase();
  return query ? sessions.filter((s) => s.title.toLowerCase().includes(query)) : sessions;
}

/** The sessions that are not waiting in the Undo window: a deleted session stays out of the list until its delete is sent. */
export function withoutPending(sessions: SessionSummary[], pendingIds: readonly string[]): SessionSummary[] {
  return pendingIds.length === 0 ? sessions : sessions.filter((s) => !pendingIds.includes(s.id));
}

/** The message after a delete, with a long title cut short. */
export function deletedMessage(title: string): string {
  const short = title.length > DELETED_TITLE_LENGTH ? `${title.slice(0, DELETED_TITLE_LENGTH).trimEnd()}…` : title;
  return `Deleted "${short}".`;
}

/** Puts a saved conversation first, replacing its older entry, newest updated first. */
export function upsertSession(sessions: SessionSummary[], summary: SessionSummary): SessionSummary[] {
  const rest = sessions.filter((s) => s.id !== summary.id);
  return [summary, ...rest].sort((a, b) => b.updatedAtUtc.localeCompare(a.updatedAtUtc));
}
