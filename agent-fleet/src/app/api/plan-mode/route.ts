import { proxyJson } from "../backend";

export async function GET(request: Request) {
  return proxyJson(request, "/api/plan-mode", "GET");
}

export async function POST(request: Request) {
  return proxyJson(request, "/api/plan-mode", "POST");
}
