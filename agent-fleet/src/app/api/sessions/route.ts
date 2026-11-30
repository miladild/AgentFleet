import { backendRequest, relayJson } from "../backend";

export async function GET() {
  const upstream = await backendRequest("/api/sessions", { cache: "no-store" });
  return relayJson(upstream);
}
