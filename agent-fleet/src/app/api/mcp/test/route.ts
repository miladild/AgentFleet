import { backendRequest, relayJson } from "../../backend";

// Starts an MCP server once on the backend and lists its tools, so an entry can be checked before saving.
export async function POST(request: Request) {
  try {
    const upstream = await backendRequest("/api/mcp/test", {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: await request.text(),
      cache: "no-store",
    });
    return await relayJson(upstream);
  } catch {
    return Response.json({ ok: false, tools: [], error: "Could not reach the backend." }, { status: 502 });
  }
}
