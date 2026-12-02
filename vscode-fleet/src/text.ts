import { randomUUID } from "node:crypto";

/**
 * Turns a tool result into plain text. A string that holds a JSON-encoded string is decoded, other strings are used as
 * they are, and other values are sent as JSON (an undefined result becomes empty text).
 */
export function toolResultText(content: unknown): string {
  if (typeof content !== "string") return content === undefined ? "" : JSON.stringify(content) ?? "";
  if (content.startsWith('"')) {
    try {
      const parsed = JSON.parse(content);
      if (typeof parsed === "string") return parsed;
    } catch {
      // fall through: use it as is
    }
  }
  return content;
}

/**
 * Serialises a value to JSON with object keys sorted at every depth, so equal values always give the same text. Used to
 * match the input of a plan the user confirmed with the same input when the tool is invoked.
 */
export function canonicalJson(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(canonicalJson).join(",")}]`;
  if (value && typeof value === "object") {
    const record = value as Record<string, unknown>;
    return `{${Object.keys(record)
      .sort()
      .map((key) => `${JSON.stringify(key)}:${canonicalJson(record[key])}`)
      .join(",")}}`;
  }
  return JSON.stringify(value) ?? "null";
}

/** A tool call being assembled from a model's streamed reply: its id, its tool name and the arguments received so far. */
export interface ToolCallState {
  id: string;
  name: string;
  argsText: string;
}

/** Escapes the characters Markdown reads as formatting, so user text is shown exactly as written. */
export function escapeMarkdown(text: string): string {
  return text.replace(/[\\`*_{}\[\]()#+.!|>~-]/g, "\\$&");
}

// The length of the longest run of backticks in the text (0 when there is none).
function longestBacktickRun(text: string): number {
  return Math.max(0, ...Array.from(text.matchAll(/`+/g), (match) => match[0].length));
}

/** A backtick fence for a block of tool output: at least three backticks, and one more than any run of backticks in the text. */
export function toolOutputFence(text: string): string {
  return "`".repeat(Math.max(2, longestBacktickRun(text)) + 1);
}

/** Wraps text as Markdown inline code. The fence is one backtick longer than any run in the text, and line breaks and runs of spaces become single spaces. */
export function inlineCode(text: string): string {
  const fence = "`".repeat(longestBacktickRun(text) + 1);
  return `${fence} ${text.replace(/\s+/g, " ")} ${fence}`;
}

/** A short random id built from Math.random and the current time. It is not secure, so use it only to tell items apart. */
export function randomId(): string {
  return Math.random().toString(36).slice(2) + Date.now().toString(36);
}

/** The first eight characters of a random UUID, a short id for a message within one chat. */
export function shortId(): string {
  return randomUUID().slice(0, 8);
}

/** Cuts text to at most `limit` characters, and says how many characters were left out. */
export function clip(text: string, limit: number): string {
  return text.length <= limit ? text : `${text.slice(0, limit)}\n... (cut, ${text.length - limit} more characters)`;
}

/** The message of an Error, or the text of any other thrown value. Unlike `${error}`, it drops the "Error:" prefix. */
export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
