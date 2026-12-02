import { proxyJson } from "../backend";

/** Proxies the fleet status read to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/fleet-status", "GET");
}
