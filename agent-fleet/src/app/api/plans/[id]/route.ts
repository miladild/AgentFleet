import { backendRequest, relayJson } from "../../backend";

export async function GET(_request: Request, { params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/plans/${encodeURIComponent(id)}`, { cache: "no-store" });
  return relayJson(upstream);
}
