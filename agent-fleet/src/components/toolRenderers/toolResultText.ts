/** A tool result as text: a string as it is, anything else as JSON. */
export function resultText(result: unknown): string {
  return typeof result === "string" ? result : JSON.stringify(result);
}
