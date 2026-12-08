"use client";

import { useEffect, useMemo, useState } from "react";
import { hhmmss, useMachineColors, useReducedMotion, type ColorOf } from "./liveHelpers";
import { LiveEmpty } from "./LiveEmpty";
import { LogPane } from "./LiveLog";
import { ScanMap } from "./PlanningScanMap";
import { PlanningBar } from "./PlanningBar";
import { planningLogLines, planningSummary, type PlanningSummary } from "./planningModel";
import { targetsOf } from "./planningTargets";
import { useDocumentHidden } from "./useDocumentHidden";
import type { Turn } from "./liveTypes";
import { usePlanningFeed } from "./usePlanningFeed";

const PHASES = ["read the code", "propose a plan", "your approval", "the fleet runs it"];

function Phases({ turn }: { turn: Turn | null }) {
  const noPlan = !!turn?.ended && !turn.planId;
  const at = !turn ? 0 : turn.planId ? 2 : turn.ended ? 1 : 0;
  return (
    <ol className="live-phases">
      {PHASES.map((phase, index) => {
        const state = noPlan && index === 1 ? "failed" : index < at ? "done" : index === at && !noPlan ? "running" : "pending";
        return (
          <li key={phase} className={state}>
            <span className="dot">{state === "done" ? "✔" : state === "failed" ? "✖" : index + 1}</span>
            {noPlan && index === 1 ? "answered without a plan" : phase}
          </li>
        );
      })}
    </ol>
  );
}

function PlanningProgress({ turn, animate }: { turn: Turn | null; animate: boolean }) {
  return (
    <div className="live-progress" aria-hidden="true">
      <div className="fill" style={{ transform: `scaleX(${turn?.planId ? 0.5 : turn?.ended ? 0.25 : 0.1})` }} />
      {animate && <div className="shine" />}
    </div>
  );
}

function NoPlanBanner({ turn }: { turn: Turn }) {
  return (
    <div className="live-banner warn">
      <div className="head">
        <span className="icon">◇</span>
        <b>NO PLAN THIS TIME</b>
        <span className="muted">the planner answered in the chat</span>
      </div>
      {turn.answer && <div className="hint answer">{turn.answer}</div>}
      <div className="hint">
        To get a plan, ask for one: in VS Code <code>@fleet /plan</code> and what to do, or in the web chat with plan mode on.
      </div>
    </div>
  );
}

function PlanningFocus({
  turn,
  total,
  targets,
  summary,
  color,
  animate,
}: {
  turn: Turn | null;
  total: number;
  targets: ReturnType<typeof targetsOf>["targets"];
  summary: PlanningSummary;
  color: string;
  animate: boolean;
}) {
  return (
    <section className="live-tile focus">
      <header>
        <b>planner</b> {total} looked at · {summary.reads} tool calls · {summary.calls} model calls
        <span className="spacer" />
        {turn?.surface && <span>from {turn.surface === "vscode" ? "VS Code" : turn.surface}</span>}
      </header>
      {turn?.ended && !turn.planId && <NoPlanBanner turn={turn} />}
      <ScanMap
        targets={targets}
        latest={summary.latest}
        node={summary.planner}
        model={summary.model}
        color={color}
        state={summary.state}
        since={summary.since}
        working={animate}
      />
      {summary.thought && (
        <div className="live-thought" title={summary.thought}>
          <span className="prompt">❯</span> {summary.thought}
          {summary.working && <span className="cursor" />}
        </div>
      )}
    </section>
  );
}

function PlanningSide({ turn, title }: { turn: Turn | null; title: string }) {
  return (
    <div className="live-side">
      <section className="live-tile">
        <header>
          <b>where it is</b>
        </header>
        <Phases turn={turn} />
      </section>
      <section className="live-tile">
        <header>
          <b>request</b>
          <span className="spacer" />
          {turn && hhmmss(Date.parse(turn.startedAt))}
        </header>
        <div className="live-inspector">
          <div>{turn?.request ?? "(not saved yet)"}</div>
          <div className="label">conversation</div>
          <div>{title}</div>
          <div className="label">tip</div>
          <div>Every file and search the planner goes through lands on the map; hover one for its full path. The plan shows here once it is proposed.</div>
        </div>
      </section>
    </div>
  );
}

/** The strongest machine working out a plan in one conversation, before there is a plan to show. */
export function LivePlanning({ contextId, following = false }: { contextId: string; following?: boolean }) {
  const { feed, events, error, serverOffsetMs } = usePlanningFeed(contextId);
  const nodes = useMemo(() => feed?.nodes ?? [], [feed?.nodes]);
  const colorOf: ColorOf = useMachineColors(nodes);
  const reducedMotion = useReducedMotion();
  const [filter, setFilter] = useState<number | "errors" | null>(null);
  const hidden = useDocumentHidden();
  const { targets, total } = useMemo(() => targetsOf(events), [events]);
  const log = useMemo(() => planningLogLines(events), [events]);

  const turn = feed?.turn ?? null;
  useEffect(() => {
    document.title = `${turn && !turn.ended ? "◉ " : ""}planning · Fleet live`;
  }, [turn]);

  if (!feed) return <LiveEmpty error={error} />;

  const summary = planningSummary(turn, events, nodes);
  const animate = summary.working && !reducedMotion;
  return (
    <div className={`live-root${hidden ? " live-paused" : ""}`}>
      <PlanningBar title={feed.context.title} turn={turn} summary={summary} nodes={nodes} colorOf={colorOf} following={following} serverOffsetMs={serverOffsetMs} />
      <PlanningProgress turn={turn} animate={animate} />
      <div className="live-main">
        <PlanningFocus turn={turn} total={total} targets={targets} summary={summary} color={colorOf(summary.planner)} animate={animate} />
        <PlanningSide turn={turn} title={feed.context.title} />
      </div>
      <LogPane log={log} steps={[]} filter={filter} setFilter={setFilter} colorOf={colorOf} live={summary.working} />
    </div>
  );
}
