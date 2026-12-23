import { forwardAllowed, type PathParams } from "../../backend";
import { enginePathAllowed } from "../enginePaths";
import { isFromThisComputer, listensOnThisComputerOnly } from "../localRequest";

/** The largest body accepted: a machine, an engine, an action and a token. */
const MAX_BODY_BYTES = 4 * 1024;

/** Proxies an engine read (the machines' engines, the jobs) to the backend. Any computer that can open the web UI may read. */
export async function GET(request: Request, { params }: PathParams) {
  return forward(request, (await params).path);
}

/**
 * Proxies a confirmation, a job start or a cancel to the backend. These install or remove software, so they are refused
 * here when the browser is on another computer, and always while the web UI is open to the network.
 */
export async function POST(request: Request, { params }: PathParams) {
  if (!listensOnThisComputerOnly()) {
    return Response.json(
      { error: "Engines cannot be installed or uninstalled while the web UI is open to the network. Start it for this computer only (without FLEET_WEB_HOST or -WebOnLan) to use this." },
      { status: 403 },
    );
  }
  if (!isFromThisComputer(request.headers)) {
    return Response.json(
      { error: "Engines can only be installed or uninstalled from the computer that runs the fleet. Open this page there, on localhost." },
      { status: 403 },
    );
  }
  return forward(request, (await params).path);
}

function forward(request: Request, path: string[] | undefined): Promise<Response> {
  return forwardAllowed({
    prefix: "/api/engines",
    request,
    segments: path ?? [],
    isAllowed: (joined) => enginePathAllowed(joined, request.method),
    method: request.method,
    relay: "json",
    catchUnreachable: true,
    keepQuery: false,
    maxBodyBytes: MAX_BODY_BYTES,
  });
}
