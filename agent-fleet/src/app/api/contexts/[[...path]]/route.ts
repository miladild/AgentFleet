import { forwardAllowed, PathParams } from "../../backend";

// Only the durable-record API is forwarded: the list, one context, the few actions on it, and the
// storage view and cleanup of the History settings, and thumbs up or down on an answer.
const ALLOWED = /^(|storage|cleanup|[0-9a-f-]{36}(\/(events|deliveries|artifacts|decisions|compact|export|feedback|events\/\d+\/pin))?)$/;

// No catch here: a backend that cannot be reached makes this route fail with a server error, not the 502 answer.
async function forward(request: Request, path: string[] | undefined, method: "GET" | "POST") {
  return forwardAllowed({
    prefix: "/api/contexts",
    request,
    segments: path ?? [],
    isAllowed: (joined) => ALLOWED.test(joined),
    method,
    relay: "passThrough",
    catchUnreachable: false,
    keepQuery: true,
  });
}

/** Passes a read of the durable record to the backend; a path outside the allow-list gets a 404 instead. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "GET");
}

/** Passes an action on the durable record, such as a cleanup or a feedback mark, to the backend under the same allow-list. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "POST");
}
