import { proxyJson } from "../backend";

/** Proxies the plan-mode read to the backend. */
export async function GET(request: Request) {
  return proxyJson(request, "/api/plan-mode", "GET");
}

/** Proxies a change of plan mode to the backend. */
export async function POST(request: Request) {
  return proxyJson(request, "/api/plan-mode", "POST");
}
