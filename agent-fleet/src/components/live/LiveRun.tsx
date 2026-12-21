"use client";

import { useCallback, useMemo, useState } from "react";
import { useLiveFeed } from "./useLiveFeed";
import { withRunAttempts } from "./why";
import { useMachineColors, useReducedMotion } from "./liveHelpers";
import { useNewer } from "./liveCurrent";
import { TopBar } from "./LiveTopBar";
import { HoverCard, LogPane } from "./LiveLog";
import { LiveEmpty } from "./LiveEmpty";
import { LiveRunFocus } from "./LiveRunFocus";
import { LiveRunRail } from "./LiveRunRail";
import { StepStatusAnnouncer } from "./StepStatusAnnouncer";
import { useDocumentHidden } from "./useDocumentHidden";
import { useRunSelection, useRunView } from "./useRunView";

/**
 * A plan as it runs: the pipeline, the machines doing the work and the log, updated every two seconds. following: the
 * page is /live, which moves on by itself to whatever the fleet does next.
 */
export function LiveRun({ planId, following = false }: { planId: string; following?: boolean }) {
  const { plan: fed, nodes, activity, log, error, connected, serverOffsetMs } = useLiveFeed(planId);
  const plan = useMemo(() => (fed ? withRunAttempts(fed) : null), [fed]);
  const colorOf = useMachineColors(nodes);
  const reducedMotion = useReducedMotion();
  const { selected, setSelected, filter, setFilter, inspect, select } = useRunSelection();
  const [railOpen, setRailOpen] = useState(true);
  const [hover, setHover] = useState<{ id: number; rect: DOMRect } | null>(null);
  const hidden = useDocumentHidden();
  const newer = useNewer(plan, following);
  const { steps, stages, failures, busyNodes } = useRunView(plan, activity);
  // Stable, so that pointing at a step redraws only its hover card and not the whole run.
  const onHover = useCallback(
    (id: number | null, element: HTMLElement | null) => setHover(id === null || !element ? null : { id, rect: element.getBoundingClientRect() }),
    [],
  );
  const clearSelection = useCallback(() => setSelected(null), [setSelected]);

  if (!plan) return <LiveEmpty error={error} />;

  const selectedStep = steps.find((step) => step.id === selected) ?? null;
  const hoverStep = hover ? steps.find((step) => step.id === hover.id) ?? null : null;
  const live = plan.status === "running" || plan.status === "approved";
  const done = steps.filter((step) => step.status === "done").length;

  return (
    <div className={`live-root${hidden ? " live-paused" : ""}`}>
      <TopBar plan={plan} stages={stages} nodes={nodes} colorOf={colorOf} busyNodes={busyNodes} following={following} serverOffsetMs={serverOffsetMs} />
      <div className="live-progress" aria-hidden="true">
        <div className="fill" style={{ transform: `scaleX(${steps.length ? done / steps.length : 0})` }} />
        {live && !reducedMotion && <div className="shine" />}
      </div>
      <div className={`live-main${railOpen ? "" : " rail-collapsed"}`}>
        <LiveRunFocus
          plan={plan}
          steps={steps}
          stages={stages}
          activity={activity}
          colorOf={colorOf}
          failures={failures}
          selected={selected}
          connected={connected}
          newer={newer}
          reducedMotion={reducedMotion}
          onInspect={inspect}
          onSelect={select}
          onHover={onHover}
        />
        <LiveRunRail
          railOpen={railOpen}
          onToggle={setRailOpen}
          plan={plan}
          steps={steps}
          nodes={nodes}
          activity={activity}
          log={log}
          colorOf={colorOf}
          failures={failures}
          selectedStep={selectedStep}
          busyNodes={busyNodes}
          onClearSelection={clearSelection}
        />
      </div>
      <LogPane log={log} steps={steps} filter={filter} setFilter={setFilter} colorOf={colorOf} live={live} />
      <StepStatusAnnouncer steps={steps} />
      {hover && hoverStep && <HoverCard step={hoverStep} anchor={hover.rect} log={log} activity={activity.get(hover.id)} />}
    </div>
  );
}
