"use client";

import { useCallback, useEffect, useState } from "react";
import { getJson } from "./apiClient";

/** Options for `useJsonResource`. */
export type JsonResourceOptions<R> = {
  /**
   * Turns the parsed body into the value to keep. Returning null counts as a failure. Pass a module-level function, not an
   * inline one, because `load` depends on it and a new function each render would make the hook load again every render.
   */
  read?: (raw: unknown) => R | null;
  /** The message shown when the request fails or `read` returns null. */
  failure: string;
  /** Reads the resource once on mount. Off by default, for resources that are read on demand. */
  loadOnMount?: boolean;
};

/**
 * Reads one JSON resource and keeps its value, its error and whether a read is in progress. A null `path` reads nothing.
 * A failed read keeps the last value and sets `error` to the given message. The caller decides when to read again.
 */
export function useJsonResource<R>(path: string | null, opts: JsonResourceOptions<R>) {
  const { read, failure, loadOnMount = false } = opts;
  const [data, setData] = useState<R | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const load = useCallback(async () => {
    if (path === null) return;
    setLoading(true);
    try {
      const res = await getJson<unknown>(path);
      if (!res.ok) throw new Error();
      let value: R;
      if (read) {
        const parsed = read(res.data);
        if (parsed === null) throw new Error();
        value = parsed;
      } else {
        value = res.data as R;
      }
      setData(value);
      setError(null);
    } catch {
      setError(failure);
    } finally {
      setLoading(false);
    }
  }, [path, read, failure]);

  useEffect(() => {
    if (loadOnMount) void load();
  }, [load, loadOnMount]);

  return { data, error, loading, load, setError };
}
