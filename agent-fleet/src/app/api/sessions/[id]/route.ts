import { backendRequest, proxyJson } from "../../backend";

type RouteParams = { params: Promise<{ id: string }> };

/** Reads one saved session from the backend, which owns the session data; this route only passes the request on. */
export async function GET(request: Request, { params }: RouteParams) {
  const { id } = await params;
  return proxyJson(request, `/api/sessions/${id}`, "GET");
}

/** Saves one session by passing the request body on to the backend. */
export async function PUT(request: Request, { params }: RouteParams) {
  const { id } = await params;
  return proxyJson(request, `/api/sessions/${id}`, "PUT");
}

/** Deletes one session on the backend and returns only its status, with an empty body. */
export async function DELETE(_request: Request, { params }: RouteParams) {
  const { id } = await params;
  const upstream = await backendRequest(`/api/sessions/${id}`, { method: "DELETE" });
  return new Response(null, { status: upstream.status });
}
