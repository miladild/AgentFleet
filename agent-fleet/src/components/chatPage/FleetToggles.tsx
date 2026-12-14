"use client";

import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { useHubMode, usePlanMode } from "./fleetToggleStore";

/** Button that flips the fleet between the two hub modes. It shows what the fleet is doing. */
export function HubModeToggle({ className }: { className?: string }) {
  const { mode, pending, setMode } = useHubMode();
  const isAggressive = mode === "aggressive";
  return (
    <Button
      size="sm"
      icon={isAggressive ? "moon" : "sun"}
      disabled={mode === null || pending}
      title="Aggressive mode routes ordinary chat and unpinned plan steps to the hub"
      className={cx(isAggressive && "ui-pill-amber", className)}
      onClick={() => void setMode(isAggressive ? "conservative" : "aggressive")}
    >
      {mode === null ? "Loading..." : isAggressive ? "Hub mode: Aggressive (night)" : "Hub mode: Conservative (day)"}
    </Button>
  );
}

/** Button that turns plan mode on or off. When it is on, the agent proposes a plan and waits for approval before it writes files or runs code. */
export function PlanModeToggle({ className }: { className?: string }) {
  const { enabled, pending, toggle } = usePlanMode();
  return (
    <Button
      size="sm"
      icon="plans"
      disabled={enabled === null || pending}
      aria-pressed={enabled ?? undefined}
      title="When on, the agent proposes a plan and waits for you to reply CONFIRM before writing files or running code"
      className={cx(enabled && "ui-pill-blue", className)}
      onClick={() => void toggle()}
    >
      {enabled === null ? "Loading..." : enabled ? "Plan mode: On" : "Plan mode: Off"}
    </Button>
  );
}
