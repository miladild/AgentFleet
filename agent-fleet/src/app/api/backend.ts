// The agent backend's address and the way the web UI's route handlers reach it. The routes that proxy to the backend
// import from here, so the address is read in one place and replies are passed on the same way everywhere. Only
// route handlers and the helpers they use import this module.

/** The backend's address: AGENT_URL, or the local default, with no trailing slash. */
export const BACKEND_URL = (process.env.AGENT_URL || "http://localhost:8000/").replace(/\/$/, "");

/** Sends a request to one path on the backend. The path starts with a slash and may carry a query string. */
export function backendRequest(path: string, init?: RequestInit): Promise<Response> {
  return fetch(`${BACKEND_URL}${path}`, init);
}

/** The backend's status and body, as text, under the given content type. */
export async function relayAs(upstream: Response, contentType: string): Promise<Response> {
  return new Response(await upstream.text(), {
    status: upstream.status,
    headers: { "content-type": contentType },
  });
}

/** The backend's status and body, sent as JSON. */
export function relayJson(upstream: Response): Promise<Response> {
  return relayAs(upstream, "application/json");
}

/** The backend's status and body, with the backend's own content type when it sent one. */
export function relayPassThrough(upstream: Response): Promise<Response> {
  return relayAs(upstream, upstream.headers.get("content-type") ?? "application/json");
}

/** The answer when the backend cannot be reached. */
export function backendUnreachable(): Response {
  return Response.json({ error: "Could not reach the backend. Is it running?" }, { status: 502 });
}
