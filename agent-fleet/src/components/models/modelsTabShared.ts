import type { Notice } from "@/components/shared/messages";

/** The status line of the models tab; the same shape as the shared notice. */
export type Message = Notice;

export async function readJson<T>(response: Response): Promise<T | null> {
  try {
    return (await response.json()) as T;
  } catch {
    return null;
  }
}
