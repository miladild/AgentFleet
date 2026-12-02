import type { Notice } from "@/components/shared/messages";

/** The status line of the models tab; the same shape as the shared notice. */
export type Message = Notice;

/** Reads a response body as JSON, or returns null when the body is not JSON, so a failed reply does not throw. */
export async function readJson<T>(response: Response): Promise<T | null> {
  try {
    return (await response.json()) as T;
  } catch {
    return null;
  }
}
