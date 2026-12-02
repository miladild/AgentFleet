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

export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

export async function DELETE(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}
