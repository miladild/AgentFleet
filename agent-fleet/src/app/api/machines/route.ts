import { backendRequest, backendUnreachable, relayJson } from "../backend";

/**
 * Proxies the machines view to the backend. Only the refresh switch is passed on: the machines come from the saved config,
 * never from the request.
 */
export async function GET(request: Request) {
  const refresh = new URL(request.url).searchParams.get("refresh") === "true";
  try {
    const upstream = await backendRequest(`/api/machines${refresh ? "?refresh=true" : ""}`, { cache: "no-store" });
    return relayJson(upstream);
  } catch {
    return backendUnreachable();
  }
}
