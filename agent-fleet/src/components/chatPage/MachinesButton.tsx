"use client";

import { useRef, useState } from "react";
import { statusTone } from "../shared/visionPresentation";
import { openConfig } from "../setup/setupApi";
import { Button } from "../ui/Button";
import { Popover } from "../ui/Popover";
import { useFleetStatus } from "./fleetStatusStore";
import { openMachines } from "../machines/MachinesSheet";
import { fleetDotClass, MachinesList } from "./MachinesList";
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
        <span aria-hidden="true" className="fleet-dots">
          {nodes.map((node) => (
            <span key={node.name} className={fleetDotClass(statusTone(node))} />
          ))}
        </span>
        {status ? `${nodes.filter((node) => node.ready).length} of ${nodes.length} machines answering` : "Machines"}
      </Button>
      <Popover open={open} onClose={() => setOpen(false)} anchorRef={ref}>
        <div role="dialog" aria-label="Machines and recent activity" className="fleet-popover">
          <MachinesList onOpenModels={() => setOpen(false)} />
          <RecentActivity />
          <div className="flex flex-wrap gap-2">
            <Button
              size="sm"
              icon="chip"
              onClick={() => {
                setOpen(false);
                openMachines();
              }}
            >
              Compare machines
            </Button>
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
        </div>
      </Popover>
    </>
  );
}
