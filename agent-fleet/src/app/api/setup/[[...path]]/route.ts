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

/** Proxies a setup GET to the backend when its path is on the setup allow-list; any other path gets a 404. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "GET");
}

/** Proxies a setup POST to the backend when its path is on the setup allow-list; any other path gets a 404. */
export async function POST(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "POST");
}

/** Proxies a setup PUT to the backend when its path is on the setup allow-list; any other path gets a 404. */
export async function PUT(request: Request, { params }: PathParams) {
  return forward(request, (await params).path, "PUT");
}
