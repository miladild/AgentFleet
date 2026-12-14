import { forwardAllowed, PathParams } from "../../backend";
import { modelLabPathAllowed } from "../modelLabPaths";

/** The largest body the model lab accepts: a variant request, which is a few settings and a system prompt of at most 8000 characters. */
const MAX_MODEL_LAB_BODY_BYTES = 64 * 1024;

/**
 * The largest body the dataset routes accept. The backend's file limit is 20 MB; JSON text of a file can be about twice that once
 * escaped, so this is set above it. Only the dataset routes get this limit.
 */
const MAX_DATASET_BODY_BYTES = 64 * 1024 * 1024;

async function forward(request: Request, path: string[] | undefined) {
  const segments = path ?? [];
  const maxBodyBytes = segments[0] === "datasets" ? MAX_DATASET_BODY_BYTES : MAX_MODEL_LAB_BODY_BYTES;
  return forwardAllowed({
    prefix: "/api/model-lab",
    request,
    segments,
    isAllowed: () => modelLabPathAllowed(segments, request.method),
    method: request.method,
    relay: "json",
    catchUnreachable: true,
    keepQuery: true,
    maxBodyBytes,
  });
}

/** Proxies a model lab read (machines, models, an installed model's settings, variants, settings, tasks, comparisons) to the backend. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Proxies a variant, comparison start or comparison stop to the backend. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Proxies a settings save (the source folder) to the backend. */
export async function PUT(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/** Proxies a variant delete to the backend. */
export async function DELETE(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}
