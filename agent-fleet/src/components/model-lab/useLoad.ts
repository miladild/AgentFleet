"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import type { LabResult } from "./modelLabApi";

/** Where a load is: still waiting, failed with a message, or done with its data. */
export type Load<T> = { status: "loading" } | { status: "error"; message: string } | { status: "ready"; data: T };

export type LoadOptions = {
  /**
   * A retry or refresh of the same key keeps the data on screen until the new answer comes, instead of blanking it.
   * A failed read still replaces the data with its error.
   */
  keepData?: boolean;
};

/**
 * Runs a read when its key changes and keeps its state. A read that finishes after the key changed is dropped, so an
 * old answer never replaces a newer one. `retry` runs the same read again.
 */
export function useLoad<T, K>(
  key: K,
  read: (key: K) => Promise<LabResult<T>>,
  { keepData = false }: LoadOptions = {},
): { load: Load<T>; retry: () => void } {
  const [load, setLoad] = useState<Load<T>>({ status: "loading" });
  const [attempt, setAttempt] = useState(0);
  const lastKey = useRef(key);

  useEffect(() => {
    let current = true;
    const sameKey = Object.is(lastKey.current, key);
    lastKey.current = key;
    setLoad((previous) => (keepData && sameKey && previous.status === "ready" ? previous : { status: "loading" }));
    read(key).then((result) => {
      if (!current) return;
      setLoad(result.ok ? { status: "ready", data: result.data } : { status: "error", message: result.message });
    });
    return () => {
      current = false;
    };
    // The reader is passed in fresh on each render; only the key and a retry start a new read.
  }, [key, attempt]);

  const retry = useCallback(() => setAttempt((count) => count + 1), []);
  return { load, retry };
}
