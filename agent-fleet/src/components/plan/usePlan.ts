import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useCallback, useState } from "react";
import type { Plan } from "@/wire/plan";
import { LIVE_STATUSES } from "./planPresentation";
import { getResponse } from "../shared/apiClient";
import { shareEqual } from "../shared/shareEqual";
import { useChainedPolling } from "../shared/usePolling";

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
      // An unchanged plan keeps the one held, so the card (steps, diagram) is not redrawn every few seconds.
      setPlan((current) => shareEqual(current, data));
      setError(null);
      return data;
    } catch {
      setError(BACKEND_UNREACHABLE);
      return null;
    }
  }, [planId]);

  // Poll while the plan can still change, so step progress appears as the agent works. A plan that has finished stops it.
  // A hidden tab asks for nothing; showing it again reads the plan at once.
  useChainedPolling(async () => {
    const data = await refresh();
    return data === null || LIVE_STATUSES.has(data.status) ? 3000 : undefined;
  }, [refresh], { pauseWhenHidden: true });

  return { plan, error, refresh };
}
