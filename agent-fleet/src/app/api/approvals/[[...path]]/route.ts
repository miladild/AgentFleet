import { forwardAllowed, PathParams } from "../../backend";

// Only the list and the two answers are passed on, so the browser cannot reach the rest of the backend through here.
function allowed(path: string[], method: string): boolean {
  const joined = path.join("/");
  if (method === "GET") return joined === "";
  if (method === "POST") return /^[0-9a-fA-F]{32}\/(approve|reject)$/.test(joined);
  return false;
}

async function forward(request: Request, path: string[] | undefined) {
  const segments = path ?? [];
  return forwardAllowed({
    prefix: "/api/approvals",
    request,
    segments,
    isAllowed: () => allowed(segments, request.method),
    method: request.method,
    relay: "passThrough",
    catchUnreachable: true,
    keepQuery: true,
  });
}

/** Passes the approval list request to the backend, so the page can show what is waiting for an answer. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Passes an approve or reject answer to the backend; only those two answer paths are forwarded. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}
