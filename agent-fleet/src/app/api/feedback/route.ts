import { proxyJson } from "../backend";

// Thumbs up and down per machine, for the Machines tab.
/**
 * Proxies the per-machine thumbs up and down to the backend. When the backend cannot be reached it answers an empty
 * list, so the Machines tab still loads.
 */
export async function GET(request: Request) {
  try {
    return await proxyJson(request, "/api/feedback", "GET");
  } catch {
    return Response.json([], { status: 502 });
  }
}
