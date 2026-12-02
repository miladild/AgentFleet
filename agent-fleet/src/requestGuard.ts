import { isIP } from "node:net";

// The web UI's copy of the rule in agent/Api/RequestGuard.cs. The backend refuses a request whose Host is not an
// address this machine answers to, and a browser request whose Origin is not this machine. The web UI needs the
// same rule: its API routes call the backend from the server without the browser's Origin header, so the backend
// cannot tell a page's request from the web UI's own. Keep the two in step.

type GuardRequest = {
  /** The Host header, or null when the request has none. */
  host: string | null;
  /** The Origin header, or null when there is none (only browsers send one). */
  origin: string | null;
  /** This computer's name, from os.hostname(). */
  machineName: string;
  /** The FLEET_ALLOWED_HOSTS setting: names separated by commas, semicolons or spaces. */
  allowedHosts: string | undefined;
};

type GuardVerdict = "allowed" | "refused";

/**
 * Decides whether the web UI answers a request. A request is refused when its Host is not this machine, or when a
 * browser's Origin is not this machine either.
 */
export function decideRequest(request: GuardRequest): GuardVerdict {
  const names = parseAllowedNames(request.allowedHosts);
  if (!isAllowedHost(request.host, request.machineName, names)) {
    return "refused";
  }
  if (request.origin !== null && !isAllowedOrigin(request.origin, request.host, request.machineName, names)) {
    return "refused";
  }
  return "allowed";
}

// Same separators as the backend. Names are compared without regard to case, so they are kept in lower case.
function parseAllowedNames(setting: string | undefined): string[] {
  return (setting ?? "")
    .split(/[,; ]/)
    .map((name) => name.trim().toLowerCase())
    .filter((name) => name !== "");
}

function isAllowedHost(hostHeader: string | null, machineName: string, names: string[]): boolean {
  const host = hostHeader === null ? "" : hostOnly(hostHeader.trim()).toLowerCase();
  if (host === "") {
    return false;
  }
  if (host === "localhost" || host.endsWith(".localhost")) {
    return true;
  }
  // An IP address cannot be pointed at another address by DNS, so any IP literal is accepted.
  if (isIP(host) !== 0) {
    return true;
  }
  return isMachineName(host, machineName) || names.includes(host);
}

// Only a request that carries an Origin is checked against it. "null" (sent by sandboxed pages) and anything
// that is not a web address are refused. The rule is narrower than the one for the Host: an Origin names the page
// that sent the request, and anyone can serve a page from an IP address. So it must be this computer, the very
// address the request was sent to, this machine's name, or a listed name.
function isAllowedOrigin(origin: string, hostHeader: string | null, machineName: string, names: string[]): boolean {
  let url: URL;
  try {
    url = new URL(origin);
  } catch {
    return false;
  }
  if (url.protocol !== "http:" && url.protocol !== "https:") {
    return false;
  }
  const page = hostOnly(url.hostname).toLowerCase();
  if (page === "") {
    return false;
  }
  if (isThisComputer(page) || isMachineName(page, machineName) || names.includes(page)) {
    return true;
  }
  return hostHeader !== null && page === hostOnly(hostHeader.trim()).toLowerCase();
}

// localhost and the loopback addresses. A name such as "127.example.com" is not one of them.
function isThisComputer(host: string): boolean {
  return host === "localhost" || host.endsWith(".localhost") || host === "::1" || (isIP(host) === 4 && host.startsWith("127."));
}

function isMachineName(host: string, machineName: string): boolean {
  const machine = machineName.toLowerCase();
  return host === machine || host === `${machine}.local`;
}

// "host", "host:3000", "[::1]" and "[::1]:3000" all reduce to the host alone.
function hostOnly(hostHeader: string): string {
  if (hostHeader.startsWith("[")) {
    const end = hostHeader.indexOf("]");
    return end > 0 ? hostHeader.slice(1, end) : "";
  }
  const colon = hostHeader.lastIndexOf(":");
  return colon >= 0 ? hostHeader.slice(0, colon) : hostHeader;
}
