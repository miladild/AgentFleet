import type { ContextEvent } from "@/wire/context";
/** Collapses whitespace and cuts a value to a limit with an ellipsis, so one-line previews stay short. */
export const short = (text: unknown, limit = 140) => {
  // Objects (such as tool arguments) read as JSON rather than "[object Object]".
  const raw = typeof text === "object" && text !== null ? JSON.stringify(text) : String(text ?? "");
  const value = raw.replace(/\s+/g, " ").trim();
  return value.length > limit ? `${value.slice(0, limit)}...` : value;
};

/** Returns the one-line text the timeline shows for an event, chosen by the event's kind. */
export function describe(e: ContextEvent): string {
  const p = e.payload;
  switch (e.kind) {
    case "message":
    case "message-updated": {
      const content = p.message?.content;
      const text = typeof content === "string" ? content : Array.isArray(content) ? content.map((c) => (c as { text?: string }).text ?? "").join("") : "";
      return `${p.role ?? "message"}: ${short(text)}`;
    }
    case "decision":
      return short(p.text);
    case "tool-call":
      return `${p.name} ${short(p.arguments, 100)}`;
    case "tool-result":
      return `${p.name} -> ${short(p.result, 100)}`;
    case "route":
      return `sent to ${p.node} (${p.reason})`;
    case "verification":
      return `${p.passed ? "passed" : "FAILED"} ${short(p.command, 80)}`;
    case "plan-transition":
      return `${p.to}: ${short(p.note, 120)}`;
    case "error":
      return `${[p.source, p.tool].filter(Boolean).join(" / ") || "error"}: ${short(p.message)}${p.partialOutput ? ` (partial output: ${short(p.partialOutput, 120)})` : ""}`;
    case "artifact-published":
    case "artifact-diverged":
      return short(p.path);
    default:
      return short(JSON.stringify(p), 100);
  }
}

/** Text colour classes for the event kinds the timeline highlights; other kinds use the default colour. */
export const KIND_STYLE: Record<string, string> = {
  decision: "text-ui-amber",
  "artifact-diverged": "text-ui-red",
  error: "text-ui-red",
  verification: "text-ui-green",
};
