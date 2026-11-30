import { backendRequest, relayJson } from "../backend";

export async function GET(request: Request) {
  const lines = new URL(request.url).searchParams.get("lines") ?? "150";
  const upstream = await backendRequest(`/api/logs/tail?lines=${encodeURIComponent(lines)}`, {
    cache: "no-store",
  });
  return relayJson(upstream);
}
