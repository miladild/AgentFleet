import { backendRequest, relayJson } from "../backend";

export async function GET() {
  const upstream = await backendRequest("/api/fleet-status", { cache: "no-store" });
  return relayJson(upstream);
}
