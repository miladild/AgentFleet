/** The text to show for a plan action the backend refused: its reason when it gave one, else the fallback. */
export function refusalMessage(body: unknown, fallback: string): string {
  const error = typeof body === "object" && body !== null ? (body as { error?: unknown }).error : undefined;
  return typeof error === "string" && error.trim() !== "" ? error : fallback;
}
