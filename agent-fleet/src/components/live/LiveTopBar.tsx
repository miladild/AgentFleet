import { useEffect,useState } from "react";
import type { LiveNode } from "@/wire/live";
import { type LivePlan } from "./useLiveFeed";
import { statusTone } from "../shared/visionPresentation";
import { statusWords } from "@/components/shared/textFormat";
import { duration } from "./liveHelpers";
import { type Stage } from "./pipelineLayout";
import { usePlanAction } from "./liveActions";
import { LiveThemeSwitch } from "./LiveThemeSwitch";

// ---------- pieces ----------

/** The top-bar clock: the time since the plan was approved, frozen once the plan has finished, next to the current time. */
export function Clock({ from, until }: { from: number | null; until: number | null }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (until !== null) return;
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, [until]);
  return (
    <>
      <span className="mod hide-narrow" title="Time since the plan was approved">
        ⏱ {from === null ? "--:--" : duration((until ?? now) - from)}
      </span>
      <span className="mod hide-narrow">{new Date(now).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", hour12: false })}</span>
    </>
  );
}

function stageStatus(stage: Stage) {
  if (stage.some((step) => step.status === "failed")) return "failed";
  if (stage.some((step) => step.status === "parked")) return "parked";
  if (stage.some((step) => step.status === "running")) return "running";
  if (stage.every((step) => step.status === "done")) return "done";
  return "pending";
}

/** The top bar of the live view: the step stages, the plan title and status, progress, the clock, machine states and a stop button while the plan runs. */
export function TopBar({
  plan,
  stages,
  nodes,
  colorOf,
  busyNodes,
  following,
}: {
  plan: LivePlan;
  stages: Stage[];
  nodes: LiveNode[];
  colorOf: (name: string | null | undefined) => string;
  busyNodes: Set<string>;
  following: boolean;
}) {
  const [acting, act] = usePlanAction(plan.id);
  const done = plan.steps.filter((step) => step.status === "done").length;
  const started = plan.approvedUtc ? Date.parse(plan.approvedUtc) : null;
  const finished = plan.status === "done" || plan.status === "blocked" || plan.status === "rejected" ? Date.parse(plan.updatedUtc) : null;

  return (
    <div className="live-bar">
      <a className="mod logo" href="/" title="Back to the chat">◢ FLEET</a>
      <span className="live-ws" aria-label="Stages">
        {stages.map((stage, index) => (
          <i key={index} className={stageStatus(stage)} title={stage.map((step) => `#${step.id} ${step.title}`).join("\n")}>
            {index + 1}
          </i>
        ))}
      </span>
      <span className="mod title" title={plan.goal}>
        <span>{plan.title}</span>
      </span>
      <span className={`mod live-status ${plan.status}`}>
        <span className="dot" />
        {statusWords(plan.status)}
      </span>
      <span className="mod">◆ {done}/{plan.steps.length}</span>
      {plan.steps.some((step) => step.status === "parked") && (
        <span className="mod parked-count" title="Steps that are parked: stuck, set aside while the rest of the plan goes on">
          ⏸ {plan.steps.filter((step) => step.status === "parked").length}
        </span>
      )}
      <Clock from={started} until={finished} />
      <span className="mod hide-narrow" aria-label="Machines">
        {nodes.map((node) => (
          <span key={node.name} title={`${node.name}: ${node.model} (${statusTone(node) === "off" ? "turned off by its Vision machine setting" : node.ready ? "ready to answer" : node.listsModels ? "model listed, but not answering" : "not ready"})`} style={{ color: node.ready ? colorOf(node.name) : "var(--muted)" }}>
            {busyNodes.has(node.name) ? "◉" : "●"} {node.name}
          </span>
        ))}
      </span>
      {plan.id !== "demo" && (plan.status === "running" || plan.status === "approved") && (
        <button type="button" className="mod danger" disabled={acting} onClick={() => act("stop")}>
          ■ stop
        </button>
      )}
      {following && (
        <span className="mod hide-narrow follow" title="This page follows the fleet: a new plan, or one being worked out, shows here by itself">
          ◎ following
        </span>
      )}
      <a className="mod hide-narrow" href="/live?pick" title="Other plans">≡</a>
      <LiveThemeSwitch />
    </div>
  );
}
