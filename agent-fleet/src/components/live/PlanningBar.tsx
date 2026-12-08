"use client";

import { Clock } from "./LiveTopBar";
import { LiveThemeSwitch } from "./LiveThemeSwitch";
import type { LiveNode } from "@/wire/live";
import type { PlanningSummary } from "./planningModel";
import type { Turn } from "./usePlanningFeed";
import type { ColorOf } from "./liveHelpers";

/** The top bar of the planning page: the request, its state, the clock and the machines. */
export function PlanningBar({
  title,
  turn,
  summary,
  nodes,
  colorOf,
  following,
  serverOffsetMs = 0,
}: {
  title: string;
  turn: Turn | null;
  summary: PlanningSummary;
  nodes: LiveNode[];
  colorOf: ColorOf;
  following: boolean;
  /** Server time minus browser time, so the elapsed timer matches the server's clock. */
  serverOffsetMs?: number;
}) {
  const { working, planner, started } = summary;
  return (
    <div className="live-bar">
      <a className="mod logo" href="/" title="Back to the chat">◢ FLEET</a>
      <span className="mod title" title={turn?.request ?? title}>
        <span>{turn?.request ?? title}</span>
      </span>
      <span className={`mod live-status ${working ? "planning" : turn?.planId ? "done" : "rejected"}`}>
        <span className="dot" />
        {working ? "planning" : turn?.planId ? "plan proposed" : "no plan"}
      </span>
      <Clock from={started} until={working || !turn ? null : Date.parse(turn.lastAt)} offset={serverOffsetMs} />
      <span className="mod hide-narrow" aria-label="Machines">
        {nodes.map((node) => (
          <span key={node.name} title={`${node.name}: ${node.model} (${node.ready ? "ready" : "not ready"})`} style={{ color: node.ready ? colorOf(node.name) : "var(--muted)" }}>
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
      <LiveThemeSwitch />
    </div>
  );
}
