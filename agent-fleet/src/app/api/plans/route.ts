import { proxyJson } from "../backend";

/** Proxies the list of plans to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/plans", "GET");
}
