import { useEffect,useState } from "react";
import type { PlanStep } from "@/wire/plan";
import type { LiveNode } from "@/wire/live";
import { RUNG_NAME, type LivePlan, type LogLine, type StepActivity } from "./useLiveFeed";
import { type Why } from "./why";
import { TierMeter,hhmmss } from "./liveHelpers";
import { sendJson } from "../shared/apiClient";

/** The side panel for the selected step: its status, machine, files, check, last check result, instructions and recent log lines, or the plan's goal when no step is selected. */
export function Inspector({
  plan,
  step,
  nodes,
  activity,
  log,
  failure,
}: {
  plan: LivePlan;
  step: PlanStep | null;
  nodes: LiveNode[];
  activity: StepActivity | undefined;
  log: LogLine[];
  failure: Why | undefined;
}) {
  if (!step) {
    return (
      <div className="live-inspector">
        <div className="label">goal</div>
        <div>{plan.goal}</div>
        {plan.workingDirectory && (
          <>
            <div className="label">project</div>
            <code>{plan.workingDirectory}</code>
          </>
        )}
        <div className="label">tip</div>
        <div>Click a step to see its instructions, its check and its last result. Hover one for its latest lines.</div>
      </div>
    );
  }
  const lastCheck = [...(plan.events ?? [])].reverse().find((event) => event.stepId === step.id &&
    (event.kind === "check-failed" || event.kind === "check-passed" || event.kind === "final-validation-failed" || event.kind === "final-validation-passed"));
  const lines = log.filter((line) => line.step === step.id).slice(-12);
  return (
    <div className="live-inspector">
      <h3>
        #{step.id} {step.title}
      </h3>
      <div>
        <span className="live-glow-text">{step.status}</span> · <TierMeter tier={step.tier} /> tier · {step.attempts} of 3 attempts
        {activity?.rung ? ` · rung ${activity.rung} (${RUNG_NAME[activity.rung] ?? "?"})${activity.round ? `, round ${activity.round}` : ""}` : ""}
        {activity?.retries ? ` · started over by the run ${activity.retries} time${activity.retries === 1 ? "" : "s"}` : ""}
        {activity?.node ? ` · model ${activity.node}` : ""}
        {activity?.workspaceNode ? ` · workspace ${activity.workspaceNode}` : ""} · {activity?.toolCalls ?? 0} tool calls
      </div>
      <MachineChoice plan={plan} step={step} nodes={nodes} />
      {step.status === "failed" && failure && (
        <>
          <div className="label">why it stopped</div>
          <div className="live-why">
            <b>{failure.short}</b>
            <span>{failure.hint}</span>
          </div>
        </>
      )}
      {step.files.length > 0 && (
        <>
          <div className="label">files</div>
          <div>{step.files.map((file) => <code key={file} style={{ display: "block" }}>{file}</code>)}</div>
        </>
      )}
      {step.verify && (
        <>
          <div className="label">check</div>
          <code>{step.verify}</code>
        </>
      )}
      {lastCheck && (
        <>
          <div className="label">{lastCheck.kind.startsWith("final-validation") ? "final validation" : "last check"} ({lastCheck.kind.endsWith("passed") ? "passed" : "failed"})</div>
          <pre>{lastCheck.detail || "(no output)"}</pre>
        </>
      )}
      <div className="label">instructions</div>
      <pre>{step.detail}</pre>
      {lines.length > 0 && (
        <>
          <div className="label">latest</div>
          <pre>{lines.map((line) => `${hhmmss(line.at)}  ${line.text}`).join("\n")}</pre>
        </>
      )}
    </div>
  );
}

function canChangeMachine(plan: LivePlan, step: PlanStep): boolean {
  if (plan.status === "awaiting-approval" && step.status === "pending") return true;
  if (plan.status === "blocked" && step.status === "failed") {
    return !hasRunningParallelPeer(plan, step);
  }
  if (step.status !== "pending" || !["approved", "running", "blocked"].includes(plan.status)) return false;

  const index = plan.steps.findIndex((candidate) => candidate.id === step.id);
  return index >= 0 && !hasRunningParallelPeer(plan, step) && plan.steps.slice(0, index).every((previous) =>
      (step.parallelGroup && previous.parallelGroup === step.parallelGroup) || previous.status === "done",
    );
}

function hasRunningParallelPeer(plan: LivePlan, step: PlanStep): boolean {
  return Boolean(step.parallelGroup && plan.steps.some((candidate) =>
    candidate.id !== step.id && candidate.parallelGroup === step.parallelGroup && candidate.status === "running",
  ));
}

function MachineChoice({ plan, step, nodes }: { plan: LivePlan; step: PlanStep; nodes: LiveNode[] }) {
  const [machine, setMachine] = useState(step.machine ?? "");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const canChange = canChangeMachine(plan, step);
  const textNodes = nodes.filter((node) => !node.vision && node.workspace && node.tier === step.tier);

  useEffect(() => setMachine(step.machine ?? ""), [step.id, step.machine]);

  async function choose(next: string) {
    const previous = machine;
    setMachine(next);
    setSaving(true);
    setError(null);
    try {
      const response = await sendJson(`/api/plans/${plan.id}/machine`, "POST", { stepId: step.id, machine: next || null });
      if (!response.ok) {
        const result = await response.json().catch(() => null);
        throw new Error(result?.error ?? "Could not change this step's machine.");
      }
    } catch (caught) {
      setMachine(previous);
      setError(caught instanceof Error ? caught.message : "Could not change this step's machine.");
    } finally {
      setSaving(false);
    }
  }

  return (
    <div className="live-route-choice">
      <label className="label" htmlFor={`step-machine-${step.id}`}>next attempt machine</label>
      <select
        id={`step-machine-${step.id}`}
        aria-label={`Machine for step #${step.id}`}
        value={machine}
        disabled={!canChange || saving}
        onChange={(event) => void choose(event.currentTarget.value)}
      >
        <option value="">Automatic ({step.tier} tier)</option>
        {machine && !textNodes.some((node) => node.name === machine) && <option value={machine}>{machine} (not configured)</option>}
        {textNodes.map((node) => (
          <option key={node.name} value={node.name} disabled={!node.ready && node.name !== machine}>
            {node.name} · {node.model}{node.ready ? "" : " (offline)"}
          </option>
        ))}
      </select>
      <small>{saving ? "saving…" : canChange ? `The task stays ${step.tier}; this only changes its machine.` : step.status === "running" ? "A running step cannot be moved." : "Available when this step is ready or failed."}</small>
      {error && <span role="alert" className="live-route-error">{error}</span>}
    </div>
  );
}
