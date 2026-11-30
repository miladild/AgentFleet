import { backendRequest, relayJson } from "../backend";

export async function GET() {
  const upstream = await backendRequest("/api/fleet-mode", { cache: "no-store" });
  return relayJson(upstream);
}

export async function POST(request: Request) {
  const body = await request.text();
  const upstream = await backendRequest("/api/fleet-mode", {
    method: "POST",
    headers: { "content-type": "application/json" },
    body,
  });
  return relayJson(upstream);
}
