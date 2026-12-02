import { backendRequest, proxyJson } from "../../backend";

type RouteParams = { params: Promise<{ id: string }> };

export async function GET(request: Request, { params }: RouteParams) {
  const { id } = await params;
  return proxyJson(request, `/api/sessions/${id}`, "GET");
}

export async function PUT(request: Request, { params }: RouteParams) {
  const { id } = await params;
  return proxyJson(request, `/api/sessions/${id}`, "PUT");
}

export async function DELETE(_request: Request, { params }: RouteParams) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/sessions/${id}`, { method: "DELETE" });
  return new Response(null, { status: upstream.status });
}
