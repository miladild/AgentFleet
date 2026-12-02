import { useEffect, useRef, useState } from "react";
import type { PlanStep } from "../plan/PlanCard";

/** The one-off flash a step shows after a status change: a burst when it finished, a glitch when it failed or parked. */
export type StepFlash = "burst" | "glitch";

const FLASH_MS = 1200;

/**
 * Steps whose status just changed: a finished step flashes once ("burst"), a failed or parked one glitches once
 * ("glitch"). A step can only be in one of the two at a time, because both are set together by one change.
 */
export function useStepTransitions(steps: PlanStep[]) {
  const previous = useRef(new Map<number, string>());
  const [burst, setBurst] = useState<Set<number>>(new Set());
  const [glitch, setGlitch] = useState<Set<number>>(new Set());
  useEffect(() => {
    const done: number[] = [];
    const failed: number[] = [];
    for (const step of steps) {
      const before = previous.current.get(step.id);
      if (before && before !== step.status) {
        if (step.status === "done") done.push(step.id);
        if (step.status === "failed" || step.status === "parked") failed.push(step.id);
      }
      previous.current.set(step.id, step.status);
    }
    if (done.length === 0 && failed.length === 0) return;
    setBurst(new Set(done));
    setGlitch(new Set(failed));
    const timer = setTimeout(() => {
      setBurst(new Set());
      setGlitch(new Set());
    }, FLASH_MS);
    return () => clearTimeout(timer);
  }, [steps]);

  return (id: number): StepFlash | undefined => (burst.has(id) ? "burst" : glitch.has(id) ? "glitch" : undefined);
}
