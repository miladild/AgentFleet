import { proxyJson } from "../backend";

/** Proxies the fleet configuration read to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/fleet-config", "GET");
}

/** Proxies a save of the fleet configuration to the backend. */
export async function PUT(request: Request) {
  return proxyJson(request, "/api/fleet-config", "PUT");
}
