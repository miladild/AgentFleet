// The agent backend's address and the way the web UI's route handlers reach it. The routes that proxy to the backend
// import from here, so the address is read in one place and replies are passed on the same way everywhere. Only
// route handlers and the helpers they use import this module.

import { readLabBody } from "./lab/labBody";

/** The backend's address: AGENT_URL, or the local default, with no trailing slash. */
const BACKEND_URL = (process.env.AGENT_URL || "http://localhost:8000/").replace(/\/$/, "");

/** Sends a request to one path on the backend. The path starts with a slash and may carry a query string. */
export function backendRequest(path: string, init?: RequestInit): Promise<Response> {
  return fetch(`${BACKEND_URL}${path}`, init);
}

/** The backend's status and body, as text, under the given content type. */
export async function relayAs(upstream: Response, contentType: string): Promise<Response> {
  // A 204 (no content) cannot carry a body, so an empty one is passed on without it.
  if (upstream.status === 204 || upstream.status === 304) return new Response(null, { status: upstream.status });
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

/** The parameters of a catch-all route: the path segments after its folder, absent at the folder itself. */
export type PathParams = { params: Promise<{ path?: string[] }> };

/**
 * Sends a request to one backend path and relays the reply as JSON. A GET carries no body; any other method sends the
 * request's text as a JSON body.
 */
export async function proxyJson(request: Request, path: string, method: string): Promise<Response> {
  const hasBody = method !== "GET";
  const upstream = await backendRequest(path, {
    method,
    headers: hasBody ? { "content-type": "application/json" } : undefined,
    body: hasBody ? await request.text() : undefined,
    cache: "no-store",
  });
  return relayJson(upstream);
}

/** What a catch-all proxy route forwards, and how the backend's reply is passed on. */
type ForwardOptions = {
  /** The backend route the path is added to, such as /api/lab. */
  prefix: string;
  request: Request;
  /** The path segments after the route's folder. */
  segments: string[];
  /** Decides from the joined path whether the request may be forwarded; a refusal gets a 404 and nothing is sent. */
  isAllowed: (path: string) => boolean;
  method: string;
  relay: "json" | "passThrough";
  /** Whether a failure to reach the backend becomes the 502 answer. When false, the error reaches the framework. */
  catchUnreachable: boolean;
  /** Whether the request's query string is sent on to the backend. */
  keepQuery: boolean;
  /** The largest body accepted; a larger one gets a 413 and is not sent. Without it the whole body is read. */
  maxBodyBytes?: number;
};

/**
 * Forwards a request that a catch-all route accepts to the backend and relays the reply. The allow-list check comes
 * first, so a refused path or method never reaches the backend.
 */
export async function forwardAllowed(opts: ForwardOptions): Promise<Response> {
  const joined = opts.segments.join("/");
  if (!opts.isAllowed(joined)) return new Response("Not found", { status: 404 });
  const search = opts.keepQuery ? new URL(opts.request.url).search : "";
  const path = `${opts.prefix}${joined ? `/${joined}` : ""}${search}`;
  if (!opts.catchUnreachable) return forwardTo(opts, path);
  try {
    return await forwardTo(opts, path);
  } catch {
    return backendUnreachable();
  }
}

/** Reads the request body, sends it on to the backend path and relays the reply. */
async function forwardTo(opts: ForwardOptions, path: string): Promise<Response> {
  const hasBody = opts.method !== "GET";
  let body: string | undefined;
  if (hasBody) {
    if (opts.maxBodyBytes === undefined) {
      body = await opts.request.text();
    } else {
      const limited = await readLabBody(opts.request, opts.maxBodyBytes);
      if (limited === null) {
        const megabytes = opts.maxBodyBytes / (1024 * 1024);
        return Response.json({ error: `The request is larger than ${megabytes} MB.` }, { status: 413 });
      }
      body = limited;
    }
  }
  const upstream = await backendRequest(path, {
    method: opts.method,
    headers: hasBody ? { "content-type": "application/json" } : undefined,
    body,
    cache: "no-store",
  });
  return opts.relay === "json" ? relayJson(upstream) : relayPassThrough(upstream);
}
