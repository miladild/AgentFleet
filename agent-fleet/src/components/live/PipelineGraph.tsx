import { memo, useMemo, useRef } from "react";
import type { PlanStep } from "@/wire/plan";
import { waitingOn } from "@/components/plan/planModel";
import { NO_SIBLINGS } from "./liveHelpers";
import { type Edge, type Stage, drawnDependencies, layout } from "./pipelineLayout";
import { PipelinePacket } from "./PipelinePacket";
import { useDashMarch } from "./useDashMarch";
import { PipelineStepNode } from "./PipelineStepNode";
import { edgeKind, parallelSiblings } from "./pipelineStepModel";
import type { StepActivity } from "./useLiveFeed";
import { useStageSize } from "./useStageSize";
import { useStepTransitions } from "./useStepTransitions";
import type { Why } from "./why";

function PipelineEdges({ edges, width, height, reducedMotion }: { edges: Edge[]; width: number; height: number; reducedMotion: boolean }) {
  const hotEdges = edges.filter((edge) => edgeKind(edge) === "hot");
  const svg = useRef<SVGSVGElement>(null);
  useDashMarch(svg, ".live-edge.hot", !reducedMotion && hotEdges.length > 0);
  return (
    <>
      <svg ref={svg} width={width} height={height} aria-hidden="true">
        {edges.map((edge, index) => {
          const kind = edgeKind(edge);
          return (
            <g key={index}>
              {kind === "hot" && <path className="live-edge-glow" d={edge.d} />}
              <path className={`live-edge ${kind}`} d={edge.d} />
            </g>
          );
        })}
      </svg>
      {!reducedMotion &&
        hotEdges.map((edge, index) => <PipelinePacket key={`${edge.from.step.id}-${edge.to.step.id}`} d={edge.d} delay={index * 0.35} />)}
    </>
  );
}

// A narrow pane (VS Code's browser beside the code) stacks the steps and scrolls rather than shrinking them to fit.
function isVerticalLayout(width: number, height: number): boolean {
  return width < 760 || height > width * 1.15;
}

/** Fits the graph to the stage: never below half size; at most 1 when stacked, at most 1.15 when laid out across. */
function graphScale(size: { width: number; height: number }, graph: { width: number; height: number }, vertical: boolean): number {
  const fitWidth = (size.width - 8) / graph.width;
  return vertical
    ? Math.max(0.5, Math.min(1, fitWidth))
    : Math.max(0.5, Math.min(1.15, fitWidth, (size.height - 8) / graph.height));
}

/** Draws the plan's steps as a graph of stages and edges, scaled to fit the pane and stacked vertically when the pane is narrow. */
export const Pipeline = memo(function Pipeline({
  steps,
  stages,
  activity,
  colorOf,
  selected,
  onSelect,
  onHover,
  reducedMotion,
  failures,
}: {
  steps: PlanStep[];
  stages: Stage[];
  activity: Map<number, StepActivity>;
  colorOf: (name: string | null | undefined) => string;
  failures: Map<number, Why>;
  selected: number | null;
  onSelect: (id: number) => void;
  onHover: (id: number | null, element: HTMLElement | null) => void;
  reducedMotion: boolean;
}) {
  const { box, size } = useStageSize();
  const vertical = isVerticalLayout(size.width, size.height);
  const pairs = useMemo(() => drawnDependencies(steps), [steps]);
  const graph = useMemo(() => layout(stages, vertical, pairs), [stages, vertical, pairs]);
  // The steps each step runs alongside, worked out once per plan so the step cards are not redrawn for nothing.
  const siblingsOf = useMemo(() => parallelSiblings(stages), [stages]);
  const holdingBack = useMemo(() => new Map(steps.map((step) => [step.id, waitingOn(steps, step)])), [steps]);
  const scale = graphScale(size, graph, vertical);
  const flashOf = useStepTransitions(steps);

  return (
    <div className="live-stage" ref={box}>
      <div style={{ width: graph.width * scale, height: graph.height * scale, margin: "0 auto" }}>
        <div className="live-graph" style={{ width: graph.width, height: graph.height, transform: `scale(${scale})` }}>
          <PipelineEdges edges={graph.edges} width={graph.width} height={graph.height} reducedMotion={reducedMotion} />
          {graph.placed.map((placed) => (
            <PipelineStepNode
              key={placed.step.id}
              placed={placed}
              siblings={siblingsOf.get(placed.step.id) ?? NO_SIBLINGS}
              waiting={holdingBack.get(placed.step.id) ?? NO_SIBLINGS}
              activity={activity.get(placed.step.id)}
              color={colorOf(activity.get(placed.step.id)?.node)}
              colorOf={colorOf}
              failure={failures.get(placed.step.id)}
              selected={selected === placed.step.id}
              flash={flashOf(placed.step.id)}
              onSelect={onSelect}
              onHover={onHover}
            />
          ))}
        </div>
      </div>
    </div>
  );
});
