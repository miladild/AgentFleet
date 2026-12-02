import { backendRequest, relayJson } from "../../backend";

/** Proxies one plan's record to the backend, with the plan id encoded for the path. */
export async function GET(_request: Request, { params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/plans/${encodeURIComponent(id)}`, { cache: "no-store" });
  return relayJson(upstream);
}
