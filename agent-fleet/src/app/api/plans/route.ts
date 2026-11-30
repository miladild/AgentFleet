import { backendRequest, relayJson } from "../backend";

export async function GET() {
  const upstream = await backendRequest("/api/plans", { cache: "no-store" });
  return relayJson(upstream);
}
