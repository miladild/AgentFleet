import { backendRequest, relayJson } from "../../backend";

/**
 * Proxies the list of models a machine offers, looked up by that machine's URL, to the backend. The machine's engine (the "api"
 * setting) goes along when it is given: an address alone cannot tell Junie Local from Ollama.
 */
export async function GET(request: Request) {
  const params = new URL(request.url).searchParams;
  const url = params.get("url") ?? "";
  const api = params.get("api");
  const upstream = await backendRequest(`/api/fleet-config/models?url=${encodeURIComponent(url)}${api ? `&api=${encodeURIComponent(api)}` : ""}`, {
    cache: "no-store",
  });
  return relayJson(upstream);
}
