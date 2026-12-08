import type { ContextSummary, RecordEvent } from "@/wire/context";
import { backend, backendRead, nodesOf } from "../../liveRecord";
import { planningTurn, projectRoot, toTurnLine, TURN_KINDS } from "../../liveEventText";
import type { LiveEvent } from "@/wire/live";

/** The most record events read per tick; a full page means more are waiting. */
const PAGE = 500;

/**
 * The strongest machine working out a plan in one conversation, for the live view: what was asked, the files and
 * searches it went through, what it said, and whether a plan came of it. Only the latest turn, cut down to a line per
 * event; the tool results (whole files) stay here.
 */
export async function GET(request: Request, { params }: { params: Promise<{ contextId: string }> }) {
  const { contextId } = await params;
  if (!/^[0-9a-f-]{36}$/i.test(contextId)) return Response.json({ error: "Not a conversation id." }, { status: 404 });
  const after = Number(new URL(request.url).searchParams.get("after") ?? "0") || 0;

  const [read, contexts, nodes] = await Promise.all([
    backendRead<RecordEvent[]>(`/api/contexts/${contextId}/events?kind=${TURN_KINDS}&limit=300`),
    backend<ContextSummary[]>("/api/contexts"),
    nodesOf(),
  ]);
  const marks = read.data;
  if (!marks) {
    // Only the backend's own 404 means the conversation is gone; no answer or a 5xx means it is down for now.
    return read.status === 404
      ? Response.json({ error: "This conversation no longer exists." }, { status: 404 })
      : Response.json({ error: "Could not reach the backend." }, { status: 502 });
  }
  const turn = planningTurn(marks);

  // The turn's own events, tool calls and results included, since the last tick: read in order from the cursor (or
  // the turn's start), so a burst while the tab was hidden is caught up page by page rather than cut to the newest.
  let events: LiveEvent[] = [];
  let more = false;
  let cursor = after;
  if (turn) {
    const from = Math.max(after, turn.startId - 1);
    const recent = (await backend<RecordEvent[]>(`/api/contexts/${contextId}/events?afterEventId=${from}&limit=${PAGE}`)) ?? [];
    more = recent.length >= PAGE;
    const calls = await backend<RecordEvent[]>(`/api/contexts/${contextId}/events?kind=tool-call&limit=60`);
    const root = projectRoot((calls ?? []).filter((event) => event.id >= turn.startId && event.taskId === null));
    events = recent
      .filter((event) => event.id >= turn.startId && event.id > after)
      .map((event) => toTurnLine(event, root))
      .filter((event): event is LiveEvent => event !== null)
      .sort((a, b) => a.id - b.id);
    // Events cut from the feed still move the cursor, so the next page starts after this one.
    if (recent.length > 0) cursor = recent[recent.length - 1].id;
  }

  return Response.json(
    {
      context: { id: contextId, title: contexts?.find((summary) => summary.id === contextId)?.title ?? "conversation" },
      turn,
      events,
      nextAfter: cursor,
      more,
      nodes,
      serverTime: new Date().toISOString(),
    },
    { headers: { "cache-control": "no-store" } },
  );
}
