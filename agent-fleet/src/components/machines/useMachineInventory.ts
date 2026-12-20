"use client";

import type { MachineInventory } from "@/wire/machines";
import { useCallback, useEffect, useRef, useState } from "react";
import { getJson } from "../shared/apiClient";
import { isWellFormedInventory } from "./machinesModel";

/** How often the view asks again while a machine's hardware is still being read. */
const CHECKING_POLL_MS = 2500;

/**
 * Reads the machines view while the panel is open: once when it opens, again every few seconds while a hardware reading is
 * still running, and on demand (refresh reads the hardware again). A failed read keeps what was shown and says so.
 */
export function useMachineInventory(open: boolean) {
  const [data, setData] = useState<MachineInventory | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  // Only the newest request may write: a slow answer to an older one must not replace a newer one.
  const latest = useRef(0);

  const load = useCallback(async (refresh: boolean) => {
    const id = ++latest.current;
    setLoading(true);
    const res = await getJson<unknown>(`/api/machines${refresh ? "?refresh=true" : ""}`, { timeoutMs: 30_000 });
    if (id !== latest.current) return;
    setLoading(false);
    if (res.ok && isWellFormedInventory(res.data)) {
      setData(res.data);
      setError(null);
    } else {
      setError(res.status === 0 || res.status === 502
        ? "Could not reach the fleet backend. Showing what was read last."
        : "The machines could not be read. Showing what was read last.");
    }
  }, []);

  useEffect(() => {
    if (open) void load(false);
    else latest.current++;
  }, [open, load]);

  const checking = data?.machines.some((machine) => machine.hardware.state === "checking") ?? false;
  useEffect(() => {
    if (!open || !checking || loading) return;
    const timer = setTimeout(() => void load(false), CHECKING_POLL_MS);
    return () => clearTimeout(timer);
  }, [open, checking, loading, data, load]);

  const refresh = useCallback(() => load(true), [load]);
  return { data, error, loading, refresh };
}
