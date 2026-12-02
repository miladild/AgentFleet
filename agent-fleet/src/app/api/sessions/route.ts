import { backendRequest, relayJson } from "../backend";

/** Lists the saved chat sessions from the backend; the answer is never cached because the list changes with every chat. */
export async function GET() {
  const upstream = await backendRequest("/api/sessions", { cache: "no-store" });
  return relayJson(upstream);
}
