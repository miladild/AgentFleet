import { useEffect, useRef, useState } from "react";
import type { PlanStep } from "@/wire/plan";
import { statusChangeText } from "./pipelineStepModel";

/**
 * A visually hidden polite live region that tells screen readers when a step changes status. The first step list is
 * not announced, only changes after it, and log lines never are.
 */
export function StepStatusAnnouncer({ steps }: { steps: PlanStep[] }) {
  const previous = useRef(new Map<number, string>());
  const [message, setMessage] = useState("");
  useEffect(() => {
    const text = statusChangeText(previous.current, steps);
    previous.current = new Map(steps.map((step) => [step.id, step.status]));
    if (text) setMessage(text);
  }, [steps]);
  return (
    <div className="sr-only" role="status" aria-live="polite" aria-atomic="true">
      {message}
    </div>
  );
}
