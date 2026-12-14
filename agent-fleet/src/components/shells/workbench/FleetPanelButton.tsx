"use client";

import { usePlanInbox, waitingPlanCount } from "../../parts";
import { Badge } from "../../ui/Badge";
import { Button } from "../../ui/Button";

/**
 * Shows or hides the fleet pane (or opens it as a drawer). The count of plans waiting for approval stays on it, so
 * it is seen while the pane is away.
 */
export function FleetPanelButton({ shown, onClick }: { shown: boolean; onClick: () => void }) {
  const waiting = waitingPlanCount(usePlanInbox().plans);
  return (
    <Button
      variant="ghost"
      size="sm"
      icon="panelRight"
      aria-label="Fleet panel"
      aria-pressed={shown}
      title={`Machines, hub mode, plans and context${waiting > 0 ? ` (${waiting} waiting for approval)` : ""}`}
      onClick={onClick}
    >
      <span className="wb-fleet-label">Fleet</span>
      {waiting > 0 && <Badge>{waiting}</Badge>}
    </Button>
  );
}
