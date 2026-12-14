import { openPanel, usePanel } from "../panels/panelStore";
import { getResponse } from "../shared/apiClient";
import { usePolling } from "../shared/usePolling";
import { Button } from "../ui/Button";
import { Sheet, SheetBody } from "../ui/Sheet";
import type { PlanSummary } from "@/wire/plan";
import { PlanCard } from "./PlanCard";
import { receivePlans, usePlanInbox } from "./planInboxStore";
import { PlansList } from "./PlansList";

/** Every plan the agent has proposed, so a run left going overnight can be checked in the morning: what was
 * planned, what got done, and where it stopped. */
export function PlansSheet() {
  const { open, planId, zIndex, close } = usePanel("plans");
  const { plans } = usePlanInbox();

  usePolling((isCurrent) =>
    getResponse("/api/plans", { cache: "no-store" })
      .then((res) => res.json())
      .then((data: PlanSummary[]) => {
        if (isCurrent()) receivePlans(data);
      })
      .catch(() => {}),
  4000, { enabled: open });

  return (
    <Sheet
      open={open}
      onClose={close}
      zIndex={zIndex}
      title={planId ? "Plan" : "Plans"}
      headerExtra={
        planId && (
          <Button size="sm" variant="ghost" className="ml-auto" onClick={() => openPanel("plans")}>
            Back to list
          </Button>
        )
      }
    >
      <SheetBody>
        {planId ? (
          <PlanCard planId={planId} />
        ) : (
          <>
            <p className="plans-lead">Every plan the agent has proposed: what was planned, what got done, and where it stopped.</p>
            <PlansList plans={plans} onSelect={(id) => openPanel("plans", { planId: id })} />
          </>
        )}
      </SheetBody>
    </Sheet>
  );
}
