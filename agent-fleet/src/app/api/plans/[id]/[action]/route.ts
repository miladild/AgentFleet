import { backendRequest, relayAs, relayJson } from "../../../backend";

// approve, reject, stop, skip, retry (one step) and machine selection are POSTs; only these actions are forwarded.
const POST_ACTIONS = new Set(["approve", "reject", "stop", "skip", "retry", "machine"]);

/** Forwards a plan action (approve, reject, stop, skip, retry or machine) to the backend; any other action gets a 404. */
export async function POST(request: Request, { params }: { params: Promise<{ id: string; action: string }> }) {
  const { id, action } = await params;
  if (!POST_ACTIONS.has(action)) return new Response("Not found", { status: 404 });
  const query = new URL(request.url).search;
  const body = action === "machine" || action === "approve" ? await request.text() : undefined;
  const upstream = await backendRequest(`/api/plans/${encodeURIComponent(id)}/${action}${query}`, {
    method: "POST",
    ...(body === undefined ? {} : { headers: { "content-type": request.headers.get("content-type") ?? "application/json" }, body }),
  });
  return relayJson(upstream);
}

// markdown is the plan itself; report is what happened while it ran.
const GET_ACTIONS = new Set(["markdown", "report"]);

/** Relays a plan's markdown or run report to the browser as markdown text; any other action gets a 404. */
export async function GET(_request: Request, { params }: { params: Promise<{ id: string; action: string }> }) {
  const { id, action } = await params;
  if (!GET_ACTIONS.has(action)) return new Response("Not found", { status: 404 });
  const upstream = await backendRequest(`/api/plans/${encodeURIComponent(id)}/${action}`, { cache: "no-store" });
  return relayAs(upstream, "text/markdown; charset=utf-8");
}
