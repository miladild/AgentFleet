import { proxyJson } from "../backend";

export async function GET(request: Request) {
  return proxyJson(request, "/api/fleet-config", "GET");
}

export async function PUT(request: Request) {
  return proxyJson(request, "/api/fleet-config", "PUT");
}
