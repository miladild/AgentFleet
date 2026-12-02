import { setupPathAllowed } from "../setupPaths";
import { forwardAllowed, PathParams } from "../../backend";

// The setup checklist and the fixes it can make: model downloads, starting Ollama, Ollama updates, and the sandbox settings.

// Nothing here is logged: the key install request carries a password for one SSH sign-in.
async function forward(request: Request, path: string[] | undefined, method: "GET" | "POST" | "PUT") {
  return forwardAllowed({
    prefix: "/api/setup",
    request,
    segments: path ?? [],
    isAllowed: setupPathAllowed,
    method,
    relay: "passThrough",
    catchUnreachable: true,
    keepQuery: true,
  });
}

export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "GET");
}

export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "POST");
}

export async function PUT(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "PUT");
}
