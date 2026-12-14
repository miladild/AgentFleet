"use client";

import { useRef, useState } from "react";
import { statusTone } from "../shared/visionPresentation";
import { machineDotClass } from "../config/machineCardModel";
import { openConfig } from "../setup/setupApi";
import { Button } from "../ui/Button";
import { Popover } from "../ui/Popover";
import { useFleetStatus } from "./fleetStatusStore";
import { MachinesList } from "./MachinesList";
import { RecentActivity } from "./RecentActivity";

/** A compact "N of M machines answering" button that opens the machines and the recent activity. */
export function MachinesButton({ className }: { className?: string }) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLButtonElement>(null);
  const status = useFleetStatus();
  const nodes = status?.nodes ?? [];

  return (
    <>
      <Button
        ref={ref}
        size="sm"
        className={className}
        aria-haspopup="dialog"
        aria-expanded={open}
        title="Machines and recent activity"
        onClick={() => setOpen((current) => !current)}
      >
        <span aria-hidden="true" className="inline-flex gap-1">
          {nodes.map((node) => (
            <span key={node.name} className={`inline-block w-2 h-2 rounded-full ${machineDotClass(statusTone(node))}`} />
          ))}
        </span>
        {status ? `${nodes.filter((node) => node.ready).length} of ${nodes.length} machines answering` : "Machines"}
      </Button>
      <Popover open={open} onClose={() => setOpen(false)} anchorRef={ref}>
        <div role="dialog" aria-label="Machines and recent activity" className="w-[min(22rem,calc(100vw-2rem))] space-y-3 p-2">
          <MachinesList />
          <RecentActivity />
          <Button
            size="sm"
            icon="server"
            onClick={() => {
              setOpen(false);
              openConfig("machines");
            }}
          >
            Machine settings
          </Button>
        </div>
      </Popover>
    </>
  );
}
