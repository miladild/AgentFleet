import { forwardAllowed, PathParams } from "../../backend";

// Trying a tool, testing a command tool, what helper programs exist, and importing MCP servers from other apps.
const ALLOWED = /^(prerequisites|run|custom\/test|import)$/;

// The query string is not forwarded: none of these endpoints reads one.
async function forward(request: Request, path: string[] | undefined, method: "GET" | "POST") {
  return forwardAllowed({
    prefix: "/api/tools",
    request,
    segments: path ?? [],
    isAllowed: (joined) => ALLOWED.test(joined),
    method,
    relay: "passThrough",
    catchUnreachable: true,
    keepQuery: false,
  });
}

/** Proxies a tools GET to the backend when its path is one of the tool endpoints; any other path gets a 404. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "GET");
}

/** Proxies a tools POST to the backend when its path is one of the tool endpoints; any other path gets a 404. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "POST");
}
