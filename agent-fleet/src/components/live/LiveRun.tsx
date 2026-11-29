"use client";

import { useEffect,useMemo,useState } from "react";
import { useLiveFeed } from "./useLiveFeed";
import { stepFailures,withRunAttempts,type Why } from "./why";
import { useMachineColors,useReducedMotion } from "./liveHelpers";
import { useNewer } from "./liveCurrent";
import { stagesOf } from "./pipelineLayout";
import { TopBar } from "./LiveTopBar";
import { PlanBanner } from "./LiveBanners";
import { Pipeline } from "./PipelineGraph";
import { Machines } from "./LiveMachines";
import { Inspector } from "./LiveInspector";
import { HoverCard,LogPane } from "./LiveLog";
export { useMachineColors, TierMeter, hhmmss, useReducedMotion } from "./liveHelpers";
export { Clock } from "./LiveTopBar";
export { LogPane } from "./LiveLog";
export { type LiveCurrent } from "./liveCurrent";

// ---------- the page ----------

/**
 * A plan as it runs: the pipeline, the machines doing the work and the log, updated every two seconds. following: the
 * page is /live, which moves on by itself to whatever the fleet does next.
 */
export function LiveRun({ planId, following = false }: { planId: string; following?: boolean }) {
  const { plan: fed, nodes, activity, log, error, connected } = useLiveFeed(planId);
  const plan = useMemo(() => (fed ? withRunAttempts(fed) : null), [fed]);
  const colorOf = useMachineColors(nodes);
  const reducedMotion = useReducedMotion();
  const [selected, setSelected] = useState<number | null>(null);
  const [filter, setFilter] = useState<number | "errors" | null>(null);
  const [railOpen, setRailOpen] = useState(true);
  const [hover, setHover] = useState<{ id: number; rect: DOMRect } | null>(null);
  const [hidden, setHidden] = useState(false);
  const newer = useNewer(plan, following);

  useEffect(() => {
    const onVisibility = () => setHidden(document.hidden);
    document.addEventListener("visibilitychange", onVisibility);
    return () => document.removeEventListener("visibilitychange", onVisibility);
  }, []);

  useEffect(() => {
    if (plan) document.title = `${plan.status === "running" ? "● " : ""}${plan.title} · Fleet live`;
  }, [plan]);

  const steps = useMemo(() => plan?.steps ?? [], [plan?.steps]);
  const stages = useMemo(() => stagesOf(steps), [steps]);
  const failures = useMemo(() => (plan ? stepFailures(plan) : new Map<number, Why>()), [plan]);
  const busyNodes = useMemo(
    () => new Set(steps.filter((step) => step.status === "running").map((step) => activity.get(step.id)?.node).filter((name): name is string => !!name)),
    [steps, activity],
  );

  if (!plan) {
    return (
      <div className="live-root">
        <div className="live-empty" style={{ gridRow: "1 / -1" }}>
          <span className="live-glow-text">{error ?? "connecting to the fleet…"}</span>
        </div>
      </div>
    );
  }

  const selectedStep = steps.find((step) => step.id === selected) ?? null;
  const hoverStep = hover ? steps.find((step) => step.id === hover.id) ?? null : null;
  const live = plan.status === "running" || plan.status === "approved";
  const done = steps.filter((step) => step.status === "done").length;
  const failedSteps = steps.filter((step) => step.status === "failed").length;
  const parkedSteps = steps.filter((step) => step.status === "parked").length;
  const inspect = (id: number) => {
    setSelected(id);
    setFilter(id);
  };

  return (
    <div className={`live-root${hidden ? " live-paused" : ""}`}>
      <TopBar plan={plan} stages={stages} nodes={nodes} colorOf={colorOf} busyNodes={busyNodes} following={following} />
      <div className="live-progress" aria-hidden="true">
        <div className="fill" style={{ transform: `scaleX(${steps.length ? done / steps.length : 0})` }} />
        {live && !reducedMotion && <div className="shine" />}
      </div>
      <div className={`live-main${railOpen ? "" : " rail-collapsed"}`}>
        <section className="live-tile focus">
          <header>
            <b>pipeline</b> {stages.length} stages · {steps.length} steps
            <span className="spacer" />
            {!connected && <span style={{ color: "var(--red)" }}>reconnecting…</span>}
            <span>{plan.workingDirectory}</span>
          </header>
          {newer && newer.kind !== "none" && (
            <a className="live-banner info compact" href={newer.kind === "planning" ? `/live?context=${newer.contextId}` : `/live/${newer.planId}`}>
              <span className="icon">◉</span>
              {newer.kind === "planning" ? (
                <span>a new plan is being worked out in this conversation</span>
              ) : (
                <span>
                  newer in this conversation: <b>{newer.title}</b> ({newer.status.replace("-", " ")})
                </span>
              )}
              <span className="go">watch ▸</span>
            </a>
          )}
          <PlanBanner plan={plan} onInspect={inspect} />
          <Pipeline
            steps={steps}
            stages={stages}
            activity={activity}
            colorOf={colorOf}
            failures={failures}
            selected={selected}
            onSelect={(id) => {
              setSelected((current) => (current === id ? null : id));
              setFilter((current) => (current === id ? null : id));
            }}
            onHover={(id, element) => setHover(id === null || !element ? null : { id, rect: element.getBoundingClientRect() })}
            reducedMotion={reducedMotion}
          />
        </section>
        <details
          className="live-rail"
          open={railOpen}
          onToggle={(event) => setRailOpen(event.currentTarget.open)}
        >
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
                  <button type="button" onClick={() => setSelected(null)} style={{ color: "var(--muted)" }}>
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
      </div>
      <LogPane log={log} steps={steps} filter={filter} setFilter={setFilter} colorOf={colorOf} live={live} />
      {hover && hoverStep && <HoverCard step={hoverStep} anchor={hover.rect} log={log} activity={activity.get(hover.id)} />}
    </div>
  );
}
