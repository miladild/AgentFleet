import { useCallback, useEffect, useState } from "react";
import type { Plan } from "./planModel";
import { LIVE_STATUSES } from "./planPresentation";
import { getResponse } from "../shared/apiClient";

export function usePlan(planId: string) {
  const [plan, setPlan] = useState<Plan | null>(null);
  const [error, setError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    try {
      const res = await getResponse(`/api/plans/${planId}`, { cache: "no-store" });
      if (!res.ok) {
        setError(res.status === 404 ? "This plan no longer exists." : "Could not load the plan.");
        return null;
      }
      const data: Plan = await res.json();
      setPlan(data);
      setError(null);
      return data;
    } catch {
      setError("Could not reach the backend.");
      return null;
    }
  }, [planId]);

  // Poll while the plan can still change, so step progress appears as the agent works.
  useEffect(() => {
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    const tick = async () => {
      const data = await refresh();
      if (!stopped && (data === null || LIVE_STATUSES.has(data.status))) timer = setTimeout(tick, 3000);
    };
    tick();
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [refresh]);

  return { plan, error, refresh };
}
