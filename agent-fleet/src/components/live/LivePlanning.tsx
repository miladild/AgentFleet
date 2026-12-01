"use client";

import { useEffect, useMemo, useState } from "react";
import { hhmmss, useMachineColors, useReducedMotion } from "./liveHelpers";
import { Clock } from "./LiveTopBar";
import { LogPane } from "./LiveLog";
import type { LogLine } from "./useLiveFeed";
import { ScanMap } from "./PlanningScanMap";
import { targetsOf } from "./planningTargets";
import { usePlanningFeed, type Turn } from "./usePlanningFeed";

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

// ---------- the page ----------

/** The strongest machine working out a plan in one conversation, before there is a plan to show. */
export function LivePlanning({ contextId, following = false }: { contextId: string; following?: boolean }) {
  const { feed, events, error } = usePlanningFeed(contextId);
  const nodes = useMemo(() => feed?.nodes ?? [], [feed?.nodes]);
  const colorOf = useMachineColors(nodes);
  const reducedMotion = useReducedMotion();
  const [filter, setFilter] = useState<number | "errors" | null>(null);
  const [hidden, setHidden] = useState(false);

  useEffect(() => {
    const onVisibility = () => setHidden(document.hidden);
    document.addEventListener("visibilitychange", onVisibility);
    return () => document.removeEventListener("visibilitychange", onVisibility);
  }, []);

  const { targets, total } = useMemo(() => targetsOf(events), [events]);
  // Tool calls and results carry no machine in the record: they are the planner's, the machine of the latest model call.
  const log: LogLine[] = useMemo(() => {
    let planner: string | null = null;
    return events.map((event) => {
      if (event.kind === "route" && event.node) planner = event.node;
      return {
        key: `r${event.id}`,
        at: Date.parse(event.at),
        step: null,
        node: event.node ?? (event.kind === "plan-transition" ? null : planner),
        kind: event.kind,
        text: event.text,
        tone:
          event.kind === "tool-result"
            ? event.ok === false
              ? "bad"
              : "dim"
            : event.kind === "assistant-output"
              ? "accent"
              : event.kind === "route"
                ? "dim"
                : event.kind === "plan-transition"
                  ? "good"
                  : "info",
      } satisfies LogLine;
    });
  }, [events]);

  const turn = feed?.turn ?? null;
  useEffect(() => {
    document.title = `${turn && !turn.ended ? "◉ " : ""}planning · Fleet live`;
  }, [turn]);

  if (!feed) {
    return (
      <div className="live-root">
        <div className="live-empty" style={{ gridRow: "1 / -1" }}>
          <span className="live-glow-text">{error ?? "connecting to the fleet…"}</span>
        </div>
      </div>
    );
  }

  const working = !!turn && !turn.ended && !turn.planId;
  const lastRoute = [...events].reverse().find((event) => event.kind === "route");
  const planner = lastRoute?.node ?? nodes[0]?.name ?? "hub";
  const plannerNode = nodes.find((node) => node.name === planner);
  const lastEvent = events[events.length - 1];
  const thought = [...events].reverse().find((event) => event.kind === "assistant-output")?.text ?? null;
  const latest = [...events].reverse().find((event) => event.kind === "tool-call")?.id ?? -1;
  const reads = events.filter((event) => event.kind === "tool-call").length;
  const calls = events.filter((event) => event.kind === "route").length;
  const state = !turn
    ? "waiting for a request"
    : turn.planId
      ? "plan proposed"
      : turn.ended
        ? "answered in the chat"
        : lastEvent?.kind === "route"
          ? "thinking"
          : lastEvent?.kind === "tool-call"
            ? "reading"
            : "working";
  const started = turn ? Date.parse(turn.startedAt) : null;

  return (
    <div className={`live-root${hidden ? " live-paused" : ""}`}>
      <div className="live-bar">
        <a className="mod logo" href="/" title="Back to the chat">◢ FLEET</a>
        <span className="mod title" title={turn?.request ?? feed.context.title}>
          <span>{turn?.request ?? feed.context.title}</span>
        </span>
        <span className={`mod live-status ${working ? "planning" : turn?.planId ? "done" : "rejected"}`}>
          <span className="dot" />
          {working ? "planning" : turn?.planId ? "plan proposed" : "no plan"}
        </span>
        <Clock from={started} until={working || !turn ? null : Date.parse(turn.lastAt)} />
        <span className="mod hide-narrow" aria-label="Machines">
          {nodes.map((node) => (
            <span key={node.name} title={`${node.name}: ${node.model} (${node.ready ? "ready" : "not ready"})`} style={{ color: node.ready ? colorOf(node.name) : "#565f89" }}>
              {working && node.name === planner ? "◉" : "●"} {node.name}
            </span>
          ))}
        </span>
        {following && (
          <span className="mod hide-narrow follow" title="This page follows the fleet: the plan shows here as soon as it is proposed">
            ◎ following
          </span>
        )}
        <a className="mod hide-narrow" href="/live?pick" title="Plans">≡</a>
      </div>
      <div className="live-progress" aria-hidden="true">
        <div className="fill" style={{ transform: `scaleX(${turn?.planId ? 0.5 : turn?.ended ? 0.25 : 0.1})` }} />
        {working && !reducedMotion && <div className="shine" />}
      </div>
      <div className="live-main">
        <section className="live-tile focus">
          <header>
            <b>planner</b> {total} looked at · {reads} tool calls · {calls} model calls
            <span className="spacer" />
            {turn?.surface && <span>from {turn.surface === "vscode" ? "VS Code" : turn.surface}</span>}
          </header>
          {turn?.ended && !turn.planId && (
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
          )}
          <ScanMap
            targets={targets}
            latest={latest}
            node={planner}
            model={plannerNode?.model ?? ""}
            color={colorOf(planner)}
            state={state}
            // The model writes for a while before anything reaches the record: how long it has been at it.
            since={working && lastEvent?.kind === "route" ? Date.parse(lastEvent.at) : null}
            working={working && !reducedMotion}
          />
          {thought && (
            <div className="live-thought" title={thought}>
              <span className="prompt">❯</span> {thought}
              {working && <span className="cursor" />}
            </div>
          )}
        </section>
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
              <div>{feed.context.title}</div>
              <div className="label">tip</div>
              <div>Every file and search the planner goes through lands on the map; hover one for its full path. The plan shows here once it is proposed.</div>
            </div>
          </section>
        </div>
      </div>
      <LogPane log={log} steps={[]} filter={filter} setFilter={setFilter} colorOf={colorOf} live={working} />
    </div>
  );
}
