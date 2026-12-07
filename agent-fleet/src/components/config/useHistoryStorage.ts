import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useCallback, useState } from "react";
import { getResponse } from "../shared/apiClient";
import type { HistoryStorageResponse } from "@/wire/context";

/** Reads the record's size and the cleanup preview for a given age limit. */
export function useHistoryStorage() {
  const [info, setInfo] = useState<HistoryStorageResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async (olderThanDays: number) => {
    try {
      const res = await getResponse(`/api/contexts/storage?olderThanDays=${olderThanDays}`, { cache: "no-store" });
      if (!res.ok) {
        setError(res.status === 404 ? "This backend is older and has no history settings yet. Deploy the new build." : "Could not read the record.");
        return;
      }
      setInfo(await res.json());
      setError(null);
    } catch {
      setError(BACKEND_UNREACHABLE);
    }
  }, []);

  return { info, error, setError, load };
}
