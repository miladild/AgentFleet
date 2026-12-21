import { demoPayload } from "./demo";
import type { RecordEvent } from "@/wire/context";
import { backend, nodesOf } from "../liveRecord";
import { toLive } from "../liveEventText";
import type { LiveEvent } from "@/wire/live";
import type { Plan } from "@/wire/plan";
import { backendRequest } from "../../backend";
import { runLogMark } from "@/components/live/liveFeedPolicy";

/** The most record events read per tick (the backend's own limit); a full page means more are waiting. */
const RECORD_PAGE = 1000;

/**
 * One small answer per tick for the live view: the plan, the new events of its durable record cut down to a line
 * each, and which machines are up. The record's events carry whole files (a write_file call holds the file), so they
 * are read here, next to the backend, and never sent to the browser as they are.
 */
export async function GET(request: Request, { params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const search = new URL(request.url).searchParams;
  const after = Number(search.get("after") ?? "0") || 0;
  const seen = search.get("seen");
  if (id === "demo") return Response.json(demoPayload(after), { headers: { "cache-control": "no-store" } });
  if (!/^[0-9a-f]{32}$/i.test(id)) return Response.json({ error: "Not a plan id." }, { status: 404 });

  let plan: Plan;
  // Set when the backend left the run log out because it is the one the page holds.
  let omitted = false;
  try {
    const query = seen ? `?seen=${encodeURIComponent(seen)}` : "";
    const upstream = await backendRequest(`/api/plans/${id}${query}`, { cache: "no-store" });
    if (!upstream.ok) {
      return Response.json({ error: upstream.status === 404 ? "This plan no longer exists." : "Could not load the plan." }, { status: upstream.status });
    }
    omitted = seen !== null && upstream.headers.get("x-run-log-unchanged") === "1";
    plan = await upstream.json();
  } catch {
    return Response.json({ error: "Could not reach the backend." }, { status: 502 });
  }

  const root = plan.workingDirectory ?? null;
  const [contextEvents, nodes] = await Promise.all([
    plan.contextId
      ? backend<RecordEvent[]>(`/api/contexts/${plan.contextId}/events?afterEventId=${after}&limit=${RECORD_PAGE}`).then((list) =>
          list ?? [],
        )
      : Promise.resolve([] as RecordEvent[]),
    nodesOf(),
  ]);
  const events = contextEvents
    .filter((event) => event.id > after)
    .map((event) => toLive(event, id, root))
    .filter((event): event is LiveEvent => event !== null)
    .sort((a, b) => a.id - b.id);
  const nextAfter = contextEvents.length > 0 ? contextEvents[contextEvents.length - 1].id : after;

  // The run log is most of the answer (up to hundreds of entries); it is left out while it is the one the page holds.
  const runLog = omitted ? seen! : runLogMark(plan.events);
  const runLogUnchanged = seen !== null && seen === runLog;
  // The run log's details (a failing check's output) are long; the view shows a few lines of each.
  const runEvents = runLogUnchanged
    ? undefined
    : (plan.events ?? []).map((event) => {
        const detail = event.detail ?? "";
        return { ...event, detail: detail.length > 1500 ? `${detail.slice(0, 1499)}…` : detail };
      });
  return Response.json(
    {
      plan: { ...plan, events: runEvents },
      runLog,
      runLogUnchanged,
      events,
      nodes,
      nextAfter,
      // A full page of the record means more is waiting: the page reads the next one at once.
      more: contextEvents.length >= RECORD_PAGE,
      serverTime: new Date().toISOString(),
    },
    { headers: { "cache-control": "no-store" } },
  );
}
