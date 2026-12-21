"use client";

import { useCallback, useEffect, useMemo, useState } from "react";
import { stagesOf } from "./pipelineLayout";
import { stepFailures, type Why } from "./why";
import type { useLiveFeed, LivePlan } from "./useLiveFeed";

type Activity = ReturnType<typeof useLiveFeed>["activity"];

/** The steps of a run as the page shows them, the machines busy on a step now, and the page title. */
export function useRunView(plan: LivePlan | null, activity: Activity) {
  useEffect(() => {
    if (plan) document.title = `${plan.status === "running" ? "● " : ""}${plan.title} · Fleet live`;
  }, [plan]);

  const steps = useMemo(() => plan?.steps ?? [], [plan?.steps]);
  const stages = useMemo(() => stagesOf(steps), [steps]);
  const failures = useMemo(() => (plan ? stepFailures(plan) : new Map<number, Why>()), [plan]);
  const busyNodes = useMemo(
    () => new Set(steps.filter((step) => step.status === "running").map((step) => activity.get(step.id)?.node).filter((name): name is string => !!name)),
    [steps, activity],
  );
  return { steps, stages, failures, busyNodes };
}

/** The step the user picked, and the log filter that follows it. Picking the same step again clears both. */
export function useRunSelection() {
  const [selected, setSelected] = useState<number | null>(null);
  const [filter, setFilter] = useState<number | "errors" | null>(null);

  // The same functions for the life of the page, so the memoized parts of the run view that take them are not redrawn.
  const inspect = useCallback((id: number) => {
    setSelected(id);
    setFilter(id);
  }, []);

  const select = useCallback((id: number) => {
    setSelected((current) => (current === id ? null : id));
    setFilter((current) => (current === id ? null : id));
  }, []);

  return { selected, setSelected, filter, setFilter, inspect, select };
}
