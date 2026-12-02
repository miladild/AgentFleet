import { proxyJson } from "../backend";

/** Proxies the fleet mode read to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/fleet-mode", "GET");
}

/** Proxies a change of fleet mode to the backend. */
export async function POST(request: Request) {
  return proxyJson(request, "/api/fleet-mode", "POST");
}
