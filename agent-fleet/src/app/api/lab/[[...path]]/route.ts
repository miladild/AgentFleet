import { labPathAllowed } from "../labPaths";
import { MAX_LAB_BODY_BYTES } from "../labBody";
import { forwardAllowed, PathParams } from "../../backend";

async function forward(request: Request, path: string[] | undefined) {
  const segments = path ?? [];
  return forwardAllowed({
    prefix: "/api/lab",
    request,
    segments,
    isAllowed: () => labPathAllowed(segments, request.method),
    method: request.method,
    relay: "passThrough",
    catchUnreachable: true,
    keepQuery: true,
    maxBodyBytes: MAX_LAB_BODY_BYTES,
  });
}

/** Proxies a lab read to the backend when its path is on the lab allow-list. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Proxies a lab delete, such as a stored benchmark result, to the backend when its path is on the lab allow-list. */
export async function DELETE(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Proxies a lab action, such as starting a fit or importing results, to the backend when its path is on the lab allow-list. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}
