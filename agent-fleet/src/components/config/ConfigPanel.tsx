"use client";

import dynamic from "next/dynamic";
import { useEffect, useState } from "react";
import { openPanel } from "../panels/panelStore";
import { Button, type ButtonVariant } from "../ui/Button";
import { useFleetConfig } from "./useFleetConfig";

// The panel's tabs (machines, tools, models, sandbox, setup) are a large part of the page's code and are not needed
// until the panel opens, so they load in a chunk of their own. It is fetched while the browser is idle after the page
// has loaded, so the first opening does not wait for it.
const loadConfigDialog = () => import("./ConfigDialog");
const ConfigDialog = dynamic(() => loadConfigDialog().then((module) => module.ConfigDialog), { ssr: false });

/** Opens the fleet configuration where it was left, unsaved edits included. */
export function ConfigButton({ className, variant = "ghost", iconOnly }: { className?: string; variant?: ButtonVariant; iconOnly?: boolean }) {
  return (
    <Button
      size="sm"
      variant={variant}
      icon="gear"
      iconOnly={iconOnly}
      className={className}
      aria-label={iconOnly ? "Config" : undefined}
      title="Machines, models, tools and routing"
      onClick={() => openPanel("config")}
    >
      {!iconOnly && "Config"}
    </Button>
  );
}

/** Fleet configuration: machines, tools and routing. Everything applies when saved; nothing needs a restart. */
export function ConfigSheet() {
  const config = useFleetConfig();
  // Drawn from the first opening on. Its state (draft, tab, messages) lives here in useFleetConfig, as before, so
  // nothing is lost by loading the drawing part late.
  const [opened, setOpened] = useState(config.open);
  if (config.open && !opened) setOpened(true);
  useIdlePreload(loadConfigDialog);
  return opened ? <ConfigDialog config={config} /> : null;
}

/** Starts loading a lazily loaded part once the browser is idle, so it is ready before it is first shown. */
function useIdlePreload(load: () => Promise<unknown>) {
  useEffect(() => {
    const preload = () => void load().catch(() => {});
    if (typeof window.requestIdleCallback === "function") {
      const handle = window.requestIdleCallback(preload, { timeout: 5000 });
      return () => window.cancelIdleCallback(handle);
    }
    const timer = window.setTimeout(preload, 2000);
    return () => window.clearTimeout(timer);
  }, [load]);
}
