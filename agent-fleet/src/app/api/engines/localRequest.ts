import { isIP } from "node:net";

/**
 * Whether a request came from a browser on this computer. The backend sees every request from the web UI as local, so the
 * web UI has to tell the two apart itself. The address the page was opened on, the page's origin when the browser sent
 * one, and the sender's address must all be this computer. Next.js puts the connection's address in x-forwarded-for when
 * the request has no such header; without it the sender is unknown and the request counts as remote.
 *
 * A browser cannot change its Host header, but a program that is not a browser can write any header. So these headers only
 * count while the web UI listens on this computer alone; see listensOnThisComputerOnly.
 */
export function isFromThisComputer(headers: Headers): boolean {
  const host = headers.get("host");
  if (host === null || !isLocalUrl(`http://${host}`)) return false;

  const origin = headers.get("origin");
  if (origin !== null && !isLocalUrl(origin)) return false;

  const senders = headers.get("x-forwarded-for");
  return senders !== null && senders.split(",").every((sender) => isLoopback(sender.trim()));
}

/**
 * Whether the web UI answers this computer alone (FLEET_WEB_HOST, which defaults to 127.0.0.1). When it is open to the network,
 * a program on another computer could write headers that look local, so nothing may be installed through it at all.
 */
export function listensOnThisComputerOnly(host = process.env.FLEET_WEB_HOST): boolean {
  const address = host?.trim();
  return !address || isLocalUrl(`http://${isIP(address) === 6 ? `[${address}]` : address}`);
}

function isLocalUrl(text: string): boolean {
  try {
    const { hostname } = new URL(text);
    return hostname === "localhost" || isLoopback(hostname.replace(/^\[|\]$/g, ""));
  } catch {
    return false;
  }
}

/** The loopback addresses, including an IPv4 one written as IPv6, as a server listening on both reports it. */
function isLoopback(address: string): boolean {
  const plain = address.toLowerCase().replace(/^::ffff:(?=\d+\.)/, "");
  return plain === "::1" || (isIP(plain) === 4 && plain.startsWith("127."));
}
