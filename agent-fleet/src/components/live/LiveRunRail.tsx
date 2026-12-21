import { memo } from "react";
import { Machines } from "./LiveMachines";
import { Inspector } from "./LiveInspector";
import type { useMachineColors } from "./liveHelpers";
import type { LiveNode } from "@/wire/live";
import type { LivePlan, LogLine, StepActivity } from "./useLiveFeed";
import type { Why } from "./why";

type Step = LivePlan["steps"][number];

/** The collapsible side of a run: the machines, and the plan or the selected step. */
export const LiveRunRail = memo(function LiveRunRail({
  railOpen,
  onToggle,
  plan,
  steps,
  nodes,
  activity,
  log,
  colorOf,
  failures,
  selectedStep,
  busyNodes,
  onClearSelection,
}: {
  railOpen: boolean;
  onToggle: (open: boolean) => void;
  plan: LivePlan;
  steps: Step[];
  nodes: LiveNode[];
  activity: Map<number, StepActivity>;
  log: LogLine[];
  colorOf: ReturnType<typeof useMachineColors>;
  failures: Map<number, Why>;
  selectedStep: Step | null;
  busyNodes: Set<string>;
  onClearSelection: () => void;
}) {
  const failedSteps = steps.filter((step) => step.status === "failed").length;
  const parkedSteps = steps.filter((step) => step.status === "parked").length;
  return (
    <details className="live-rail" open={railOpen} onToggle={(event) => onToggle(event.currentTarget.open)}>
      <summary className="live-rail-summary">
        <b>machines</b>
        <span className="spacer" />
        <span>{busyNodes.size} busy</span>
        <span className={`live-rail-failures${failedSteps || parkedSteps ? " has-failures" : ""}`}>
          {failedSteps} failed{parkedSteps ? ` · ${parkedSteps} parked` : ""}
        </span>
        <span className="live-disclosure" aria-hidden="true">›</span>
      </summary>
      <div className="live-side">
        <section className="live-tile">
          <header>
            <b>machines</b>
            <span className="spacer" />
            {busyNodes.size} busy
          </header>
          <Machines nodes={nodes} steps={steps} activity={activity} log={log} colorOf={colorOf} />
        </section>
        <section className="live-tile">
          <header>
            <b>{selectedStep ? `step #${selectedStep.id}` : "plan"}</b>
            <span className="spacer" />
            {selectedStep && (
              <button type="button" onClick={onClearSelection} style={{ color: "var(--muted)" }}>
                ✕
              </button>
            )}
          </header>
          <Inspector
            plan={plan}
            step={selectedStep}
            nodes={nodes}
            activity={selectedStep ? activity.get(selectedStep.id) : undefined}
            log={log}
            failure={selectedStep ? failures.get(selectedStep.id) : undefined}
          />
        </section>
      </div>
    </details>
  );
});
