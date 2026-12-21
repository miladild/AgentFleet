/**
 * `next`, with every part that equals the matching part of `previous` replaced by that earlier part. A poll whose answer
 * did not change then hands back the very value already held, so a store or a state setter sees no change and nothing
 * is drawn again; an answer that changed in one place keeps every other part as it was, so memos and memoized rows
 * that read only those parts are not redone either.
 *
 * Meant for parsed JSON: plain objects, arrays, strings, numbers, booleans and null. Any other kind of object (a Date,
 * a Map, a class instance) is never merged: the new one is returned as it is. `next` itself is never changed.
 */
export function shareEqual<T>(previous: unknown, next: T): T {
  if (Object.is(previous, next)) return previous as T;

  if (Array.isArray(previous) && Array.isArray(next)) {
    let same = previous.length === next.length;
    const merged = next.map((item, index) => {
      const shared = shareEqual(previous[index], item);
      if (shared !== previous[index]) same = false;
      return shared;
    });
    return (same ? previous : merged) as T;
  }

  if (isPlainObject(previous) && isPlainObject(next)) {
    const nextKeys = Object.keys(next);
    let same = nextKeys.length === Object.keys(previous).length;
    const merged: Record<string, unknown> = {};
    for (const key of nextKeys) {
      const had = Object.prototype.hasOwnProperty.call(previous, key);
      const shared = had ? shareEqual(previous[key], next[key]) : next[key];
      if (!had || shared !== previous[key]) same = false;
      merged[key] = shared;
    }
    return (same ? previous : merged) as T;
  }

  return next;
}

function isPlainObject(value: unknown): value is Record<string, unknown> {
  if (value === null || typeof value !== "object") return false;
  const proto = Object.getPrototypeOf(value);
  return proto === Object.prototype || proto === null;
}
