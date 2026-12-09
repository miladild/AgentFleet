import type { FleetConfigNode, PlanLimitInEffect, PlanLimitRange } from "@/wire/config";
import { LimitNumberField } from "./LimitNumberField";
import { limitError, MACHINE_ATTEMPT_LABEL, machineAttemptPlaceholder, rangeHint } from "./runLimitsModel";

/** The fleet-wide attempt time and its range, which a machine's own attempt time falls back to and is checked against. */
export type AttemptLimitInfo = { fleetWide: PlanLimitInEffect | undefined; range: PlanLimitRange | undefined };

/** A machine's own time per round: empty uses the fleet-wide value, which the placeholder shows. */
export function MachineAttemptField({
  node,
  index,
  attemptLimit,
  onChange,
}: {
  node: FleetConfigNode;
  index: number;
  attemptLimit: AttemptLimitInfo;
  onChange: (node: FleetConfigNode) => void;
}) {
  const { fleetWide, range } = attemptLimit;
  if (!range) return null;
  return (
    <LimitNumberField
      id={`machine-${index}-attempt-minutes`}
      label={MACHINE_ATTEMPT_LABEL}
      unit={range.unit}
      value={node.attemptMinutes}
      placeholder={machineAttemptPlaceholder(fleetWide)}
      hints={[
        `The longest one round of model work on this machine may take; the timer restarts each round. Allowed: ${rangeHint(range)}. Empty uses the fleet-wide value from the Run limits tab; a slower machine may need more.`,
      ]}
      error={limitError(node.attemptMinutes, range, MACHINE_ATTEMPT_LABEL, "the fleet-wide value")}
      onChange={(attemptMinutes) => onChange({ ...node, attemptMinutes })}
    />
  );
}
