/** One event from a chat's record, such as a message, decision, tool call, route, verification or error, with its payload and whether it is pinned. */
export type ContextEvent = {
  id: number;
  taskId: string | null;
  kind: string;
  actor: string | null;
  node: string | null;
  atUtc: string;
  payload: Record<string, unknown> & { message?: { content?: unknown }; role?: string };
  pinned: boolean;
};

/** A file that earlier work recorded, with the hash it had then and whether it still matches the file on disk. */
export type Artifact = {
  id: string;
  path: string;
  version: number;
  sha256: string | null;
  exists: boolean;
  matchesRecordedHash: boolean;
};

type Handoff = {
  id: string;
  createdAtUtc: string;
  envelope: {
    fromAgent: string | null;
    toAgent: string | null;
    goal: string;
    currentTask: string;
    nextAction: string;
    completionCondition: string;
    completedWork: string[];
    verificationEvidence: string[];
  };
};

/** The full context of one chat or plan as the server returns it for the Context panel. */
export type Inspection = {
  context: { id: string; title: string; eventCount: number; messageCount: number; updatedAtUtc: string };
  recentEvents: ContextEvent[];
  handoffs: Handoff[];
  artifacts: Artifact[];
  latestCheckpoint: { kind: string; sequence: number; createdAtUtc: string } | null;
  latestSummary: { version: number; text: string; startSequence: number; endSequence: number } | null;
  preview: { text: string; eventIds: number[]; artifactIds: string[]; wasTruncated: boolean };
  pinned?: ContextEvent[] | null;
};

/** One payload sent to an agent, kept so the panel can show exactly what that agent received. */
export type Delivery = { id: number; node: string | null; atUtc: string; payload: { text?: string; eventIds?: number[]; taskId?: string | null; supplemental?: boolean } };

/** Collapses whitespace and cuts a value to a limit with an ellipsis, so one-line previews stay short. */
export const short = (text: unknown, limit = 140) => {
  const value = String(text ?? "").replace(/\s+/g, " ").trim();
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
  decision: "text-amber-300",
  "artifact-diverged": "text-red-400",
  error: "text-red-400",
  verification: "text-emerald-300",
  route: "text-sky-300",
};
