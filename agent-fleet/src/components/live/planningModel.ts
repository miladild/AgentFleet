import type { LiveEvent, LiveNode } from "@/wire/live";
import type { LogLine } from "./liveFeedModel";
import type { Turn } from "./usePlanningFeed";

/** What the planning page shows about the current turn: whether it is working, which machine runs the model that writes the plan, and how far it has got. */
export type PlanningSummary = {
  working: boolean;
  started: number | null;
  planner: string;
  model: string;
  state: string;
  latest: number;
  reads: number;
  calls: number;
  thought: string | null;
  since: number | null;
};

function toneOf(event: LiveEvent): LogLine["tone"] {
  if (event.kind === "tool-result") return event.ok === false ? "bad" : "dim";
  if (event.kind === "assistant-output") return "accent";
  if (event.kind === "route") return "dim";
  if (event.kind === "plan-transition") return "good";
  return "info";
}

/** Tool calls and results carry no machine in the record: they belong to the machine of the latest route event, which runs the model that writes the plan. */
export function planningLogLines(events: LiveEvent[]): LogLine[] {
  let planner: string | null = null;
  return events.map((event) => {
    if (event.kind === "route" && event.node) planner = event.node;
    return {
      key: `r${event.id}`,
      at: Date.parse(event.at),
      step: null,
      node: event.node ?? (event.kind === "plan-transition" ? null : planner),
      kind: event.kind,
      text: event.text,
      tone: toneOf(event),
    };
  });
}

function lastOfKind(events: LiveEvent[], kind: string): LiveEvent | undefined {
  return [...events].reverse().find((event) => event.kind === kind);
}

function planningState(turn: Turn | null, lastEvent: LiveEvent | undefined): string {
  if (!turn) return "waiting for a request";
  if (turn.planId) return "plan proposed";
  if (turn.ended) return "answered in the chat";
  if (lastEvent?.kind === "route") return "thinking";
  if (lastEvent?.kind === "tool-call") return "reading";
  return "working";
}

/** Everything the planning page shows about the turn, derived from its events and the machines. */
export function planningSummary(turn: Turn | null, events: LiveEvent[], nodes: LiveNode[]): PlanningSummary {
  const working = !!turn && !turn.ended && !turn.planId;
  const planner = lastOfKind(events, "route")?.node ?? nodes[0]?.name ?? "hub";
  const lastEvent = events[events.length - 1];
  return {
    working,
    started: turn ? Date.parse(turn.startedAt) : null,
    planner,
    model: nodes.find((node) => node.name === planner)?.model ?? "",
    state: planningState(turn, lastEvent),
    latest: lastOfKind(events, "tool-call")?.id ?? -1,
    reads: events.filter((event) => event.kind === "tool-call").length,
    calls: events.filter((event) => event.kind === "route").length,
    thought: lastOfKind(events, "assistant-output")?.text ?? null,
    // The model writes for a while before anything reaches the record: how long it has been at it.
    since: working && lastEvent?.kind === "route" ? Date.parse(lastEvent.at) : null,
  };
}
