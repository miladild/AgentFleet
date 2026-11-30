import { setupPathAllowed } from "../setupPaths";
import { backendRequest, backendUnreachable, relayPassThrough } from "../../backend";

// The setup checklist and the fixes it can make: model downloads, starting Ollama, Ollama updates, and the sandbox settings.

async function forward(request: Request, path: string[] | undefined, method: "GET" | "POST" | "PUT") {
  const joined = (path ?? []).join("/");
  if (!setupPathAllowed(joined)) return new Response("Not found", { status: 404 });
  const search = new URL(request.url).search;
  try {
    // Nothing here is logged: the key install request carries a password for one SSH sign-in.
    const upstream = await backendRequest(`/api/setup${joined ? `/${joined}` : ""}${search}`, {
      method,
      headers: method === "GET" ? undefined : { "content-type": "application/json" },
      body: method === "GET" ? undefined : await request.text(),
      cache: "no-store",
    });
    return await relayPassThrough(upstream);
  } catch {
    return backendUnreachable();
  }
}

type Context = { params: Promise<{ path?: string[] }> };

export async function GET(request: Request, { params }: Context) {
  return forward(request, (await params).path, "GET");
}

export async function POST(request: Request, { params }: Context) {
  return forward(request, (await params).path, "POST");
}

export async function PUT(request: Request, { params }: Context) {
  return forward(request, (await params).path, "PUT");
}
