/**
 * True for a plain object: not null, not an array. Used to check a value read from JSON before its fields are read.
 */
export function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

/** The items of a list that are text; anything else in the list is dropped, and a non-list gives an empty list. */
export function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((item): item is string => typeof item === "string") : [];
}
