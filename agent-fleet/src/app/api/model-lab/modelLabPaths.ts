/**
 * The backend paths under /api/model-lab that the web UI may reach through its own proxy route. Anything else is refused
 * there, so the browser cannot use the proxy to reach the rest of the backend.
 */
const ID = "[0-9a-f]{32}";
const GET = new RegExp(`^(machines|models|base|variants|settings|tasks|status|comparisons|comparisons/${ID}|datasets|datasets/${ID}/lengths|training|training/bases|training/${ID}|training/${ID}/ask|training/runtime/update)$`);
const POST = new RegExp(
  `^(variants|comparisons|comparisons/${ID}/stop|datasets|datasets/preview|training|training/ready|training/${ID}/stop|training/${ID}/register|training/${ID}/ask|training/runtime/check|training/runtime/update|training/runtime/update/stop|training/runtime/rollback)$`,
);
const PUT = /^settings$/;
const DELETE = new RegExp(`^(variants|datasets|training)/${ID}$`);

/** Whether the proxy passes this request on: the path under /api/model-lab as its segments, and the HTTP method. */
export function modelLabPathAllowed(segments: string[], method: string): boolean {
  const joined = segments.join("/");
  switch (method) {
    case "GET":
      return GET.test(joined);
    case "POST":
      return POST.test(joined);
    case "PUT":
      return PUT.test(joined);
    case "DELETE":
      return DELETE.test(joined);
    default:
      return false;
  }
}
