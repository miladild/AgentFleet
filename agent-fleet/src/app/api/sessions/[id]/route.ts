import { backendRequest, relayJson } from "../../backend";

type RouteParams = { params: Promise<{ id: string }> };

export async function GET(_request: Request, { params }: RouteParams) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/sessions/${id}`, { cache: "no-store" });
  return relayJson(upstream);
}

export async function PUT(request: Request, { params }: RouteParams) {
  const { id } = await params;
  const body = await request.text();
  const upstream = await backendRequest(`/api/sessions/${id}`, {
    method: "PUT",
    headers: { "content-type": "application/json" },
    body,
  });
  return relayJson(upstream);
}

export async function DELETE(_request: Request, { params }: RouteParams) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/sessions/${id}`, { method: "DELETE" });
  return new Response(null, { status: upstream.status });
}
