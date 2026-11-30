import { memo,useEffect,useLayoutEffect,useMemo,useRef,useState } from "react";
import { waitingOn,type PlanStep } from "../plan/PlanCard";
import { RUNG_NAME,type StepActivity } from "./useLiveFeed";
import { type Why } from "./why";
import { GLYPH,NO_SIBLINGS,TierMeter } from "./liveHelpers";
import { type Edge,NODE_H,NODE_W,type Placed,type Stage,drawnDependencies,layout } from "./pipelineLayout";

/**
 * A packet travelling along a live edge. Measured: moving it with a CSS motion path cost a fifth of the page's main
 * thread, because the browser works the position out on every frame. Here the path is sampled once and the packet
 * moves by transform keyframes, which the graphics card plays without the page's help.
 */
function Packet({ d, delay }: { d: string; delay: number }) {
  const dot = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    const element = dot.current;
    if (!element || typeof element.animate !== "function") return;
    const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
    path.setAttribute("d", d);
    const length = path.getTotalLength();
    const samples = 24;
    const keyframes = Array.from({ length: samples + 1 }, (_, index) => {
      const point = path.getPointAtLength((length * index) / samples);
      return { transform: `translate(${point.x}px, ${point.y}px)` };
    });
    const animation = element.animate(keyframes, { duration: 1600, delay: delay * 1000, iterations: Infinity, easing: "linear" });
    return () => animation.cancel();
  }, [d, delay]);
  return <span ref={dot} className="live-packet-dot" />;
}

/** Steps whose status just changed: a finished step flashes once, a failed one glitches once. */
function useTransitions(steps: PlanStep[]) {
  const previous = useRef(new Map<number, string>());
  const [burst, setBurst] = useState<Set<number>>(new Set());
  const [glitch, setGlitch] = useState<Set<number>>(new Set());
  useEffect(() => {
    const done: number[] = [];
    const failed: number[] = [];
    for (const step of steps) {
      const before = previous.current.get(step.id);
      if (before && before !== step.status) {
        if (step.status === "done") done.push(step.id);
        if (step.status === "failed" || step.status === "parked") failed.push(step.id);
      }
      previous.current.set(step.id, step.status);
    }
    if (done.length === 0 && failed.length === 0) return;
    setBurst(new Set(done));
    setGlitch(new Set(failed));
    const timer = setTimeout(() => {
      setBurst(new Set());
      setGlitch(new Set());
    }, 1200);
    return () => clearTimeout(timer);
  }, [steps]);
  return { burst, glitch };
}

const StepNode = memo(function StepNode({
  placed,
  siblings,
  waiting,
  activity,
  color,
  colorOf,
  failure,
  selected,
  burst,
  glitch,
  onSelect,
  onHover,
}: {
  placed: Placed;
  siblings: number[];
  /** The parked or stopped steps this pending step waits for. */
  waiting: number[];
  activity: StepActivity | undefined;
  color: string;
  colorOf: (name: string | null | undefined) => string;
  failure: Why | undefined;
  selected: boolean;
  burst: boolean;
  glitch: boolean;
  onSelect: (id: number) => void;
  onHover: (id: number | null, element: HTMLElement | null) => void;
}) {
  const { step } = placed;
  const node = activity?.node ?? null;
  const parked = step.status === "parked";
  const skipped = step.status === "done" && step.note?.startsWith("Skipped by the user");
  const footer =
    step.status === "running"
      ? activity?.lastAction ?? "thinking…"
      : skipped
        ? "skipped by you, not checked"
        : step.status === "done"
          ? step.attempts > 1
            ? `passed on attempt ${step.attempts}`
            : "passed its check"
          : step.status === "failed" || parked
            ? failure?.short ?? step.note ?? (parked ? "parked" : "check failed")
            : waiting.length > 0
              ? `waiting on ${waiting.map((id) => `#${id}`).join(" ")}`
              : step.verify
                ? `check: ${step.verify}`
                : "waiting";
  const glyph = skipped ? "⤼" : GLYPH[step.status] ?? "○";
  return (
    <div
      role="button"
      tabIndex={0}
      className={`live-node ${step.status}${waiting.length > 0 ? " held" : ""}${skipped ? " skipped" : ""}${selected ? " selected" : ""}${glitch ? " fresh" : ""}`}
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
        {node && (step.status === "running" || step.status === "done" || step.status === "failed" || parked) && !skipped && (
          <span className="live-chip" title="Model route" style={{ ["--m" as string]: color }}>{node}</span>
        )}
        {activity?.workspaceNode && activity.workspaceNode !== node && (step.status === "running" || step.status === "done" || step.status === "failed" || parked) && !skipped && (
          <span className="live-chip workspace" title="Worker workspace" style={{ ["--m" as string]: colorOf(activity.workspaceNode) }}>{activity.workspaceNode}</span>
        )}
        <span className="act" title={failure && (step.status === "failed" || parked) ? `${failure.short}\n\n${failure.hint}` : footer}>
          {footer}
        </span>
        {(step.attempts > 1 || (activity?.rung ?? 1) > 1 || (activity?.round ?? 1) > 1 || ((step.status === "failed" || parked) && step.attempts > 0)) && (
          <span
            className="tries"
            title={`${step.attempts} of 3 attempts (conversations) used${activity?.rung ? `\nRepair ladder: rung ${activity.rung} (${RUNG_NAME[activity.rung] ?? "?"})${activity.round ? `, round ${activity.round}` : ""}` : ""}`}
          >
            ↻ {activity?.rung ? `rung ${activity.rung}${activity.round ? ` · round ${activity.round}` : ""}` : `${step.attempts}/3`}
          </span>
        )}
      </div>
      {burst && <span className="burst" />}
    </div>
  );
});

export function Pipeline({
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
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 900, height: 400 });
  useLayoutEffect(() => {
    const element = box.current;
    if (!element) return;
    const observer = new ResizeObserver(([entry]) => setSize({ width: entry.contentRect.width, height: entry.contentRect.height }));
    observer.observe(element);
    return () => observer.disconnect();
  }, []);

  // A narrow pane (VS Code's browser beside the code) stacks the steps and scrolls rather than shrinking them to fit.
  const vertical = size.width < 760 || size.height > size.width * 1.15;
  const pairs = useMemo(() => drawnDependencies(steps), [steps]);
  const graph = useMemo(() => layout(stages, vertical, pairs), [stages, vertical, pairs]);
  // The steps each step runs alongside (a parallel group; steps that merely do not depend on each other are not "with"
  // each other), worked out once per plan so the step cards are not redrawn for nothing.
  const siblingsOf = useMemo(
    () =>
      new Map(
        stages.flatMap((stage) =>
          stage.map(
            (step) =>
              [step.id, stage.filter((other) => other.id !== step.id && step.parallelGroup && other.parallelGroup === step.parallelGroup).map((other) => other.id)] as const,
          ),
        ),
      ),
    [stages],
  );
  const holdingBack = useMemo(() => new Map(steps.map((step) => [step.id, waitingOn(steps, step)])), [steps]);
  const fitWidth = (size.width - 8) / graph.width;
  const scale = vertical
    ? Math.max(0.5, Math.min(1, fitWidth))
    : Math.max(0.5, Math.min(1.15, fitWidth, (size.height - 8) / graph.height));
  const { burst, glitch } = useTransitions(steps);
  const edgeClass = (edge: Edge) =>
    edge.to.step.status === "running" && edge.from.step.status === "done"
      ? "hot"
      : edge.to.step.status === "done" || (edge.from.step.status === "done" && edge.to.step.status !== "pending")
        ? "done"
        : "";

  return (
    <div className="live-stage" ref={box}>
      <div style={{ width: graph.width * scale, height: graph.height * scale, margin: "0 auto" }}>
        <div className="live-graph" style={{ width: graph.width, height: graph.height, transform: `scale(${scale})` }}>
          <svg width={graph.width} height={graph.height} aria-hidden="true">
            {graph.edges.map((edge, index) => {
              const kind = edgeClass(edge);
              return (
                <g key={index}>
                  {kind === "hot" && <path className="live-edge-glow" d={edge.d} />}
                  <path className={`live-edge ${kind}`} d={edge.d} />
                </g>
              );
            })}
          </svg>
          {!reducedMotion &&
            graph.edges
              .filter((edge) => edgeClass(edge) === "hot")
              .map((edge, index) => <Packet key={`${edge.from.step.id}-${edge.to.step.id}`} d={edge.d} delay={index * 0.35} />)}
          {graph.placed.map((placed) => (
            <StepNode
              key={placed.step.id}
              placed={placed}
              siblings={siblingsOf.get(placed.step.id) ?? NO_SIBLINGS}
              waiting={holdingBack.get(placed.step.id) ?? NO_SIBLINGS}
              activity={activity.get(placed.step.id)}
              color={colorOf(activity.get(placed.step.id)?.node)}
              colorOf={colorOf}
              failure={failures.get(placed.step.id)}
              selected={selected === placed.step.id}
              burst={burst.has(placed.step.id)}
              glitch={glitch.has(placed.step.id)}
              onSelect={onSelect}
              onHover={onHover}
            />
          ))}
        </div>
      </div>
    </div>
  );
}
