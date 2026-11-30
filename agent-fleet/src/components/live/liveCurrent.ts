import { useEffect,useState } from "react";
import { type LivePlan } from "./useLiveFeed";
import { getJson } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";

export type LiveCurrent =
  | { kind: "plan"; planId: string; status: string; title: string; contextId: string | null }
  | { kind: "planning"; contextId: string; title: string; ended: boolean }
  | { kind: "none" };

/**
 * Something newer in this plan's conversation (a plan being worked out, or a newer plan), checked every ten seconds
 * while this plan is not running, so a page left open on an old plan shows what came next.
 */
export function useNewer(plan: LivePlan | null, following: boolean): LiveCurrent | null {
  const [newer, setNewer] = useState<LiveCurrent | null>(null);
  const contextId = plan?.contextId ?? null;
  const planId = plan?.id ?? null;
  const quiet = !!plan && plan.status !== "running" && plan.status !== "approved";
  const watching = !following && !!contextId && quiet;
  useEffect(() => {
    if (!watching) setNewer(null);
  }, [watching, contextId, planId, quiet, following]);
  // The timer restarts when this plan or its conversation changes, and checks at once, as it did before it moved to the hook.
  usePolling(
    async (isCurrent) => {
      if (document.hidden) return;
      const result = await getJson<LiveCurrent | null>(`/api/live/current?context=${contextId}`);
      const current = result.ok ? result.data : null;
      if (!isCurrent() || !current) return;
      const differs = current.kind === "planning" ? !current.ended : current.kind === "plan" && current.planId !== planId;
      setNewer(differs ? current : null);
    },
    10_000,
    { enabled: watching, restartKey: `${contextId}|${planId}` },
  );
  return newer;
}
