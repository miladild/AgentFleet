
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

export function toolOutputFence(text: string): string {
  const longestFence = Math.max(2, ...Array.from(text.matchAll(/`+/g), (match) => match[0].length));
  return "`".repeat(longestFence + 1);
}

export function inlineCode(text: string): string {
  const fence = "`".repeat(Math.max(0, ...Array.from(text.matchAll(/`+/g), (match) => match[0].length)) + 1);
  return `${fence} ${text.replace(/\s+/g, " ")} ${fence}`;
}

export function randomId(): string {
  return Math.random().toString(36).slice(2) + Date.now().toString(36);
}

export function clip(text: string, limit: number): string {
  return text.length <= limit ? text : `${text.slice(0, limit)}\n... (cut, ${text.length - limit} more characters)`;
}

export function errorText(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
