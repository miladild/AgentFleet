"use client";

import { openPanel } from "../panels/panelStore";
import { Badge } from "../ui/Badge";
import { Button, type ButtonVariant } from "../ui/Button";
import { usePlanInbox, waitingPlanCount } from "./planInboxStore";

/** Opens the plans panel; the badge counts the plans that wait for approval. */
export function PlansButton({ className, variant = "ghost", label = "Plans" }: { className?: string; variant?: ButtonVariant; label?: string }) {
  const waiting = waitingPlanCount(usePlanInbox().plans);
  return (
    <Button
      size="sm"
      variant={variant}
      icon="plans"
      className={className}
      title="Plans the agent has proposed, and how far each one got"
      onClick={() => openPanel("plans")}
    >
      {label}
      {waiting > 0 && <Badge>{waiting}</Badge>}
    </Button>
  );
}
