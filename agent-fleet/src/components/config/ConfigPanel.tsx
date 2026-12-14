"use client";

import { openPanel } from "../panels/panelStore";
import { Button, type ButtonVariant } from "../ui/Button";
import { ConfigDialog } from "./ConfigDialog";
import { useFleetConfig } from "./useFleetConfig";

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
  return <ConfigDialog config={config} />;
}
