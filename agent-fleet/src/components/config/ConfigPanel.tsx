"use client";

import { ConfigDialog } from "./ConfigDialog";
import { useFleetConfig } from "./useFleetConfig";

/** Fleet configuration: machines, tools and routing. Everything applies when saved; nothing needs a restart. */
export function ConfigPanel() {
  const config = useFleetConfig();

  return (
    <>
      <button
        type="button"
        onClick={() => config.setOpen(true)}
        title="Machines, models, tools and routing"
        className="rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        Config
      </button>

      {config.open && <ConfigDialog config={config} />}
    </>
  );
}
