import { randomUUID } from "node:crypto";

// A tool result arrives either as plain text or as a JSON-encoded string.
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

export interface ToolCallState {
  id: string;
  name: string;
  argsText: string;
}

export function escapeMarkdown(text: string): string {
  return text.replace(/[\\`*_{}\[\]()#+.!|>~-]/g, "\\$&");
}

// The length of the longest run of backticks in the text (0 when there is none).
function longestBacktickRun(text: string): number {
  return Math.max(0, ...Array.from(text.matchAll(/`+/g), (match) => match[0].length));
}

export function toolOutputFence(text: string): string {
  return "`".repeat(Math.max(2, longestBacktickRun(text)) + 1);
}

export function inlineCode(text: string): string {
  const fence = "`".repeat(longestBacktickRun(text) + 1);
  return `${fence} ${text.replace(/\s+/g, " ")} ${fence}`;
}

export function randomId(): string {
  return Math.random().toString(36).slice(2) + Date.now().toString(36);
}

/** The first eight characters of a random UUID, a short id for a message within one chat. */
export function shortId(): string {
  return randomUUID().slice(0, 8);
}

export function clip(text: string, limit: number): string {
  return text.length <= limit ? text : `${text.slice(0, limit)}\n... (cut, ${text.length - limit} more characters)`;
}

/** The message of an Error, or the text of any other thrown value. Unlike `${error}`, it drops the "Error:" prefix. */
export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
