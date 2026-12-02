import { backendRequest, relayJson } from "../../backend";

/** Proxies the list of models a machine offers, looked up by that machine's URL, to the backend. */
export async function GET(request: Request) {
  const url = new URL(request.url).searchParams.get("url") ?? "";
  const upstream = await backendRequest(`/api/fleet-config/models?url=${encodeURIComponent(url)}`, {
    cache: "no-store",
  });
  return relayJson(upstream);
}
