import { memo } from "react";
import type { PlanStep } from "../plan/PlanCard";
import { GLYPH, TierMeter } from "./liveHelpers";
import { NODE_H, NODE_W, type Placed } from "./pipelineLayout";
import { RUNG_NAME, type StepActivity } from "./useLiveFeed";
import { isSkippedStep, showsRouteChips, stepFooter } from "./pipelineStepModel";
import type { StepFlash } from "./useStepTransitions";
import type { Why } from "./why";

function StepTries({ step, activity }: { step: PlanStep; activity: StepActivity | undefined }) {
  const rungText = activity?.rung ? `\nRepair ladder: rung ${activity.rung} (${RUNG_NAME[activity.rung] ?? "?"})${activity.round ? `, round ${activity.round}` : ""}` : "";
  return (
    <span className="tries" title={`${step.attempts} of 3 attempts (conversations) used${activity?.rung ? rungText : ""}`}>
      ↻ {activity?.rung ? `rung ${activity.rung}${activity.round ? ` · round ${activity.round}` : ""}` : `${step.attempts}/3`}
    </span>
  );
}

function showsTries(step: PlanStep, activity: StepActivity | undefined): boolean {
  const failedOrParked = step.status === "failed" || step.status === "parked";
  return step.attempts > 1 || (activity?.rung ?? 1) > 1 || (activity?.round ?? 1) > 1 || (failedOrParked && step.attempts > 0);
}

/** One step card in the pipeline graph, with its number, tier, status, routed model and footer. It is memoised so a card redraws only when its own data changes. */
export const PipelineStepNode = memo(function PipelineStepNode({
  placed,
  siblings,
  waiting,
  activity,
  color,
  colorOf,
  failure,
  selected,
  flash,
  onSelect,
  onHover,
}: {
  placed: Placed;
  siblings: number[];
  /** The parked or stopped steps this pending step waits for. */
  waiting: number[];
  activity: StepActivity | undefined;
  /** The colour of the model this step routes to. */
  color: string;
  colorOf: (name: string | null | undefined) => string;
  failure: Why | undefined;
  selected: boolean;
  flash: StepFlash | undefined;
  onSelect: (id: number) => void;
  onHover: (id: number | null, element: HTMLElement | null) => void;
}) {
  const { step } = placed;
  const node = activity?.node ?? null;
  const parked = step.status === "parked";
  const skipped = isSkippedStep(step);
  const routed = showsRouteChips(step);
  const glyph = skipped ? "⤼" : GLYPH[step.status] ?? "○";
  const footer = stepFooter(step, activity, waiting, failure);
  return (
    <div
      role="button"
      tabIndex={0}
      className={`live-node ${step.status}${waiting.length > 0 ? " held" : ""}${skipped ? " skipped" : ""}${selected ? " selected" : ""}${flash === "glitch" ? " fresh" : ""}`}
      style={{ left: placed.x, top: placed.y, width: NODE_W, height: NODE_H }}
      onClick={() => onSelect(step.id)}
      onKeyDown={(event) => event.key === "Enter" && onSelect(step.id)}
      onMouseEnter={(event) => onHover(step.id, event.currentTarget)}
      onMouseLeave={() => onHover(null, null)}
    >
      <div className="head">
        <span className="num">#{step.id}</span>
        <TierMeter tier={step.tier} />
        {siblings.length > 0 && (
          <span
            className="with"
            title={`Runs at the same time as ${siblings.map((id) => `step ${id}`).join(" and ")}, on another machine (parallel group "${step.parallelGroup}")`}
          >
            ⇉ with {siblings.map((id) => `#${id}`).join(" ")}
          </span>
        )}
        {step.status === "running" ? <span className="glyph"><span className="ring" /></span> : <span className="glyph">{glyph}</span>}
      </div>
      <div className="name">{step.title}</div>
      <div className="foot">
        {node && routed && (
          <span className="live-chip" title="Model route" style={{ ["--m" as string]: color }}>{node}</span>
        )}
        {activity?.workspaceNode && activity.workspaceNode !== node && routed && (
          <span className="live-chip workspace" title="Worker workspace" style={{ ["--m" as string]: colorOf(activity.workspaceNode) }}>{activity.workspaceNode}</span>
        )}
        <span className="act" title={failure && (step.status === "failed" || parked) ? `${failure.short}\n\n${failure.hint}` : footer}>
          {footer}
        </span>
        {showsTries(step, activity) && <StepTries step={step} activity={activity} />}
      </div>
      {flash === "burst" && <span className="burst" />}
    </div>
  );
});
