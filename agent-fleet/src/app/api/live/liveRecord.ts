// The fleet's durable record, read through the backend for the live routes: the record's events and context rows, and
// the fleet's machines. Nothing here reaches the browser as is.

import { backendRequest } from "../backend";
import type { LiveNode } from "@/wire/live";

/**
 * Reads one backend path as JSON. It returns null when the backend is unreachable, the reply is not OK or the body is
 * not JSON, so a live tick does not fail on a missing answer.
 */
export async function backend<T>(path: string): Promise<T | null> {
  return (await backendRead<T>(path)).data;
}

/**
 * Reads one backend path as JSON, with the status of the answer: 0 when the backend did not answer, so a caller can
 * tell "not found" (404) from "the backend is down". `data` is null whenever the read did not give JSON.
 */
export async function backendRead<T>(path: string): Promise<{ data: T | null; status: number }> {
  try {
    const res = await backendRequest(path, { cache: "no-store" });
    if (!res.ok) return { data: null, status: res.status };
    try {
      return { data: (await res.json()) as T, status: res.status };
    } catch {
      return { data: null, status: res.status };
    }
  } catch {
    return { data: null, status: 0 };
  }
}

/** The fleet's machines and whether each is up, read from the backend's fleet status. */
export const nodesOf = (): Promise<LiveNode[]> =>
  backend<{ nodes?: LiveNode[] }>("/api/fleet-status").then((status) => status?.nodes ?? []);
