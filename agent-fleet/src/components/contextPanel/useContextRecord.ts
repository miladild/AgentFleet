import { useCallback, useState, type Dispatch, type SetStateAction } from "react";
import { getJson } from "../shared/apiClient";
import { shareEqual } from "../shared/shareEqual";
import { usePolling } from "../shared/usePolling";
import type { Delivery, Inspection } from "@/wire/context";

type ContextRecordOptions = {
  threadId: string | null | undefined;
  open: boolean;
  setData: Dispatch<SetStateAction<Inspection | null>>;
};

/**
 * Loads the record of a chat while the panel is open, every five seconds, and the latest deliveries with it.
 * Keeps whatever was shown when a request fails; the next poll will try again.
 */
export function useContextRecord({ threadId, open, setData }: ContextRecordOptions) {
  const [deliveries, setDeliveries] = useState<Delivery[]>([]);
  const [missing, setMissing] = useState(false);

  const load = useCallback(async () => {
    if (!threadId) return;
    const res = await getJson<Inspection>(`/api/contexts/${threadId}`);
    if (res.status === 404) {
      setMissing(true);
      setData(null);
      return;
    }
    // A request that could not be sent (status 0) and any answer that is not 2xx keep what is shown. A 2xx answer
    // whose body is not JSON still clears "missing" first, as it always has, and then stops here.
    if (res.status < 200 || res.status > 299) return;
    setMissing(false);
    if (!res.ok) return;
    // An answer equal to the one held keeps it, so an open panel is not redrawn every five seconds for nothing.
    setData((held) => shareEqual(held, res.data));
    const list = await getJson<Delivery[]>(`/api/contexts/${threadId}/deliveries?limit=8`);
    if (list.ok) setDeliveries((held) => shareEqual(held, list.data));
  }, [threadId, setData]);

  // The timer restarts when the thread changes, and runs the load at once, as it did before it moved to the hook.
  usePolling(load, 5000, { enabled: open, restartKey: threadId });

  return { deliveries, missing, load };
}
