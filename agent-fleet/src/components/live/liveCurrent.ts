import { useEffect,useState } from "react";
import { type LivePlan } from "./useLiveFeed";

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
  useEffect(() => {
    if (following || !contextId || !quiet) {
      setNewer(null);
      return;
    }
    let stopped = false;
    const check = () => {
      if (document.hidden) return;
      fetch(`/api/live/current?context=${contextId}`, { cache: "no-store" })
        .then((res) => (res.ok ? res.json() : null))
        .then((current: LiveCurrent | null) => {
          if (stopped || !current) return;
          const differs = current.kind === "planning" ? !current.ended : current.kind === "plan" && current.planId !== planId;
          setNewer(differs ? current : null);
        })
        .catch(() => {});
    };
    check();
    const timer = setInterval(check, 10_000);
    return () => {
      stopped = true;
      clearInterval(timer);
    };
  }, [contextId, planId, quiet, following]);
  return newer;
}
