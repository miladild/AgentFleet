/**
 * The backend paths under /api/engines that the web UI may reach through its own proxy route. Anything else is refused
 * there, so the browser cannot use the proxy to reach the rest of the backend.
 */
const GET = /^(|jobs)$/;
const POST = /^(confirm|jobs|jobs\/[A-Za-z0-9_-]{1,64}\/cancel)$/;

/** Whether the proxy passes this request on: the path after /api/engines/, joined with slashes, and the HTTP method. */
export function enginePathAllowed(joined: string, method: string): boolean {
  if (method === "GET") return GET.test(joined);
  if (method === "POST") return POST.test(joined);
  return false;
}
