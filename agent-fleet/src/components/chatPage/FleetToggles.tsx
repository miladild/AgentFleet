"use client";

import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";
import { useHubMode, usePlanMode } from "./fleetToggleStore";

/** Button that flips the fleet between the two hub modes. It shows what the fleet is doing. */
export function HubModeToggle({ className }: { className?: string }) {
  const { mode, pending, setMode } = useHubMode();
  const isAggressive = mode === "aggressive";
  return (
    <button
      type="button"
      className={cx("fleet-switch", isAggressive && "fleet-switch-night", className)}
      disabled={mode === null || pending}
      title="Aggressive mode routes ordinary chat and unpinned plan steps to the hub"
      onClick={() => void setMode(isAggressive ? "conservative" : "aggressive")}
    >
      <Icon name={isAggressive ? "moon" : "sun"} size={14} />
      {mode === null ? "Loading..." : isAggressive ? "Hub mode: Aggressive (night)" : "Hub mode: Conservative (day)"}
    </button>
  );
}

/** Button that turns plan mode on or off. When it is on, the agent proposes a plan and waits for approval before it writes files or runs code. */
export function PlanModeToggle({ className }: { className?: string }) {
  const { enabled, pending, toggle } = usePlanMode();
  return (
    <button
      type="button"
      className={cx("fleet-switch", className)}
      disabled={enabled === null || pending}
      aria-pressed={enabled ?? undefined}
      title="When on, the agent proposes a plan and waits for you to reply CONFIRM before writing files or running code"
      onClick={() => void toggle()}
    >
      <Icon name="plans" size={14} />
      {enabled === null ? "Loading..." : enabled ? "Plan mode: On" : "Plan mode: Off"}
    </button>
  );
}
