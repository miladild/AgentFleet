import { backendRequest, relayJson } from "../backend";

export async function GET() {
  const upstream = await backendRequest("/api/fleet-config", { cache: "no-store" });
  return relayJson(upstream);
}

export async function PUT(request: Request) {
  const body = await request.text();
  const upstream = await backendRequest("/api/fleet-config", {
    method: "PUT",
    headers: { "content-type": "application/json" },
    body,
  });
  return relayJson(upstream);
}
