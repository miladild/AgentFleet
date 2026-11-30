import { backendRequest, relayJson } from "../backend";

// Thumbs up and down per machine, for the Machines tab.
export async function GET() {
  try {
    const upstream = await backendRequest("/api/feedback", { cache: "no-store" });
    return await relayJson(upstream);
  } catch {
    return Response.json([], { status: 502 });
  }
}
