import { backendRequest, backendUnreachable, relayJson } from "../../../backend";

type Context = { params: Promise<{ name: string }> };

/** The machine names the backend accepts. A name in another shape is refused here and never sent on. */
const MACHINE_NAME = /^[a-z0-9][a-z0-9-]{0,31}$/;

/**
 * Proxies the question "can the fleet start this machine's engine?" to the backend. Only the machine's name goes on, in the
 * path: the request's query and body are not read.
 */
export async function GET(_request: Request, { params }: Context) {
  return forward("GET", (await params).name);
}

/**
 * Proxies the owner's press of the start button to the backend, which starts the machine's engine when the fleet can and says
 * how it went. Only the machine's name goes on, in the path: the request's query and body are not read, so nothing in it can
 * choose what runs. The fleet starts no engine by itself.
 */
export async function POST(_request: Request, { params }: Context) {
  return forward("POST", (await params).name);
}

async function forward(method: "GET" | "POST", name: string): Promise<Response> {
  if (!MACHINE_NAME.test(name)) return new Response("Not found", { status: 404 });
  try {
    const upstream = await backendRequest(`/api/machines/${encodeURIComponent(name)}/engine`, { method, cache: "no-store" });
    return await relayJson(upstream);
  } catch {
    return backendUnreachable();
  }
}
