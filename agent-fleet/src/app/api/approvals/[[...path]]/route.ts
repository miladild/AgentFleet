import { backendRequest, backendUnreachable, relayPassThrough } from "../../backend";

// Only the list and the two answers are passed on, so the browser cannot reach the rest of the backend through here.
function allowed(path: string[], method: string): boolean {
  const joined = path.join("/");
  if (method === "GET") return joined === "";
  if (method === "POST") return /^[0-9a-fA-F]{32}\/(approve|reject)$/.test(joined);
  return false;
}

async function forward(request: Request, path: string[] | undefined) {
  const segments = path ?? [];
  if (!allowed(segments, request.method)) return new Response("Not found", { status: 404 });
  const joined = segments.join("/");
  const search = new URL(request.url).search;
  try {
    const upstream = await backendRequest(`/api/approvals${joined ? `/${joined}` : ""}${search}`, {
      method: request.method,
      headers: request.method === "GET" ? undefined : { "content-type": "application/json" },
      body: request.method === "GET" ? undefined : await request.text(),
      cache: "no-store",
    });
    return await relayPassThrough(upstream);
  } catch {
    return backendUnreachable();
  }
}

type Context = { params: Promise<{ path?: string[] }> };

export async function GET(request: Request, { params }: Context) {
  return forward(request, (await params).path);
}

export async function POST(request: Request, { params }: Context) {
  return forward(request, (await params).path);
}
