import { proxyJson } from "../backend";

export async function GET(request: Request) {
  return proxyJson(request, "/api/plans", "GET");
}
