import { backendRequest, relayJson } from "../backend";

/** Proxies the tail of the backend log to the browser; the number of lines comes from the query, 150 by default. */
export async function GET(request: Request) {
  const lines = new URL(request.url).searchParams.get("lines") ?? "150";
  const upstream = await backendRequest(`/api/logs/tail?lines=${encodeURIComponent(lines)}`, {
    cache: "no-store",
  });
  return relayJson(upstream);
}
