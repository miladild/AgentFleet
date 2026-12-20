"use client";

import { ContextButton, HubModeToggle, MachinesList, MachinesModelsButton, openConfig, PlansButton, RecentActivity } from "../../parts";
import { Button } from "../../ui/Button";

/** The right pane: the fleet, with the plans and context panels in its head. As a drawer it gets `onClose`. */
export function WorkbenchSide({ onClose }: { onClose?: () => void }) {
  return (
    <div className="wb-side-content">
      <div className="wb-side-head">
        <h2 className="wb-side-title">Fleet</h2>
        <PlansButton />
        <ContextButton />
        {onClose && <Button variant="ghost" size="sm" iconOnly icon="close" aria-label="Close the fleet panel" title="Close the fleet panel" onClick={onClose} />}
      </div>
      <div className="wb-side-body">
        <HubModeToggle />
        <MachinesList />
        <div className="flex flex-wrap gap-2">
          <MachinesModelsButton />
          <Button size="sm" icon="server" onClick={() => openConfig("machines")}>
            Machine settings
          </Button>
        </div>
        <RecentActivity />
      </div>
    </div>
  );
}
