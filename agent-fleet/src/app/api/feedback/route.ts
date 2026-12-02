import { proxyJson } from "../backend";

// Thumbs up and down per machine, for the Machines tab.
export async function GET(request: Request) {
  try {
    return await proxyJson(request, "/api/feedback", "GET");
  } catch {
    return Response.json([], { status: 502 });
  }
}
