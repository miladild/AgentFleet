// The fleet's durable record, read through the backend for the live routes: the record's events and context rows, and
// the fleet's machines. Nothing here reaches the browser as is.

import { backendRequest } from "../backend";
import type { LiveNode } from "@/wire/live";

/**
 * Reads one backend path as JSON. It returns null when the backend is unreachable, the reply is not OK or the body is
 * not JSON, so a live tick does not fail on a missing answer.
 */
export async function backend<T>(path: string): Promise<T | null> {
  try {
    const res = await backendRequest(path, { cache: "no-store" });
    return res.ok ? ((await res.json()) as T) : null;
  } catch {
    return null;
  }
}

/** The fleet's machines and whether each is up, read from the backend's fleet status. */
export const nodesOf = (): Promise<LiveNode[]> =>
  backend<{ nodes?: LiveNode[] }>("/api/fleet-status").then((status) => status?.nodes ?? []);
