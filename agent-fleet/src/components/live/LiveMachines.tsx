import { useMemo } from "react";
import type { PlanStep } from "@/wire/plan";
import type { LiveNode } from "@/wire/live";
import { type LogLine, type StepActivity } from "./useLiveFeed";
import { statusTone } from "../shared/visionPresentation";

/** The machine tiles for the live view: each machine with what it is doing now and a bar chart of its tool calls over the last two minutes. */
export function Machines({
  nodes,
  steps,
  activity,
  log,
  colorOf,
}: {
  nodes: LiveNode[];
  steps: PlanStep[];
  activity: Map<number, StepActivity>;
  log: LogLine[];
  colorOf: (name: string | null | undefined) => string;
}) {
  // Tool calls per machine in twelve ten-second slots: the last two minutes of work, as bars.
  const bars = useMemo(() => {
    const now = Date.now();
    const counts = new Map<string, number[]>();
    for (const line of log) {
      if (line.kind !== "tool-call" || line.step === null || now - line.at > 120_000) continue;
      const node = activity.get(line.step)?.workspaceNode ?? activity.get(line.step)?.node;
      if (!node) continue;
      const slots = counts.get(node) ?? new Array(12).fill(0);
      slots[Math.min(11, Math.floor((now - line.at) / 10_000))] += 1;
      counts.set(node, slots);
    }
    return counts;
  }, [log, activity]);

  return (
    <div className="live-machines">
      {nodes.map((node) => {
        const working = steps.filter((step) => step.status === "running" &&
          (activity.get(step.id)?.node === node.name || activity.get(step.id)?.workspaceNode === node.name));
        const slots = (bars.get(node.name) ?? new Array(12).fill(0)).slice().reverse();
        const peak = Math.max(1, ...slots);
        return (
          <div
            key={node.name}
            className={`live-machine${working.length ? " busy" : ""}${node.ready || statusTone(node) === "off" ? "" : " down"}`}
            style={{ ["--m" as string]: colorOf(node.name) }}
          >
            <div className="live-core">
              <i />
              <i />
              <b />
            </div>
            <div className="who">
              <b>{node.name}</b>
              <small>{node.model}</small>
            </div>
            <div className="doing">
              {!node.ready ? statusTone(node) === "off" ? "turned off by setting" : node.listsModels ? "model listed, but not answering" : node.reachable ? "model not listed" : "not reachable" : working.length ? working.map((step) => {
                const route = activity.get(step.id);
                const role = route?.node === node.name ? "model" : "workspace";
                return `#${step.id} ${role}: ${step.title}`;
              }).join(" · ") : "idle"}
            </div>
            <div className="live-bars" aria-hidden="true">
              {slots.map((count, index) => (
                <i key={index} style={{ transform: `scaleY(${count === 0 ? 0.06 : 0.2 + (0.8 * count) / peak})` }} />
              ))}
            </div>
          </div>
        );
      })}
    </div>
  );
}
