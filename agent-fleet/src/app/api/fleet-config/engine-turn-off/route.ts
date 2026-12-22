import { proxyJson } from "../../backend";

/** Proxies the read of the latest turn-off of the engines a machine switch left unused to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/fleet-config/engine-turn-off", "GET");
}
