import { useMemo } from "react";
import { waitingOn } from "@/components/plan/planModel";
import { type LivePlan } from "./useLiveFeed";
import { blockOf,stepFailures } from "./why";
import { usePlanAction } from "./liveActions";

// ---------- what needs the user ----------

/**
 * The plan's state when it needs the user: waiting for approval, blocked at a step (why, and what to do), stopped, or
 * rejected. Nothing while it runs or once it is done.
 */
export function PlanBanner({ plan, onInspect }: { plan: LivePlan; onInspect: (id: number) => void }) {
  const [acting, act] = usePlanAction(plan.id);
  const block = useMemo(() => blockOf(plan), [plan]);
  if (plan.id === "demo") return null;

  if (plan.status === "awaiting-approval") {
    return (
      <div className="live-banner accent">
        <div className="head">
          <span className="icon">◆</span>
          <b>WAITING FOR YOUR APPROVAL</b>
          <span className="muted">{plan.steps.length} steps · nothing has changed yet</span>
        </div>
        <div className="hint">Read the steps below (click one for its instructions and check). Approving starts the run on your machines.</div>
        <div className="actions">
          <button type="button" className="primary" disabled={acting} onClick={() => act("approve")}>
            ▶ approve and run
          </button>
          <button type="button" disabled={acting} onClick={() => act("reject")}>
            ✕ reject
          </button>
        </div>
      </div>
    );
  }

  if (plan.status === "rejected") {
    return (
      <div className="live-banner dim">
        <div className="head">
          <span className="icon">✕</span>
          <b>REJECTED</b>
          <span className="muted">this plan will not run</span>
        </div>
      </div>
    );
  }

  if (!block) return <ParkedBanner plan={plan} skipId={null} onInspect={onInspect} />;
  const { step, stopped, why, machines, ladder } = block;
  const endless = why.short.includes("never finishes");
  const environment = why.short.startsWith("environment issue:");
  return (
    <div className={`live-banner ${stopped ? "warn" : "bad"}`} role="alert">
      <div className="head">
        <span className="icon">{stopped ? "■" : "⚠"}</span>
        <b>{stopped ? "STOPPED" : "BLOCKED"}</b>
        {step && (
          <span>
            at{" "}
            <button type="button" className="link" onClick={() => onInspect(step.id)}>
              #{step.id} {step.title}
            </button>
          </span>
        )}
        {!stopped && step && (
          <span className="muted">
            {step.attempts > 0
              ? environment
                ? `stopped after ${step.attempts} attempt${step.attempts === 1 ? "" : "s"}`
                : `${ladder.rounds} round${ladder.rounds === 1 ? "" : "s"}, ${step.attempts} attempt${step.attempts === 1 ? "" : "s"}${ladder.rung > 1 ? `, rung ${ladder.rung}` : ""}`
              : "no attempt spent"}{machines.length > 0 ? ` · ${machines.join(" → ")}` : ""}
          </span>
        )}
      </div>
      <div className="why">{why.short}</div>
      <div className="hint">{why.hint}</div>
      <div className="actions">
        {stopped ? (
          <button type="button" className="primary" disabled={acting} onClick={() => act("approve")}>
            ▶ resume
          </button>
        ) : (
          <>
            {!endless && (
              <button type="button" className="primary" disabled={acting} onClick={() => (step ? act("retry", step) : act("approve"))} title={environment ? "Fix the hub toolchain first, then try this step again" : "A fresh repair ladder for this step, then what was waiting for it"}>
                ↻ retry step {step?.id}
              </button>
            )}
            {step && (
              <button type="button" className={endless ? "primary" : ""} disabled={acting} onClick={() => act("skip", step)} title="Count this step as done without its check, and go on">
                ⤼ skip step {step.id} and go on
              </button>
            )}
          </>
        )}
        {step && (
          <button type="button" disabled={acting} onClick={() => onInspect(step.id)}>
            ▤ details
          </button>
        )}
      </div>
      <ParkedBanner plan={plan} skipId={step?.id ?? null} onInspect={onInspect} />
    </div>
  );
}

/**
 * The steps that were parked: stuck, set aside so the rest of the plan can go on, each with why and the two things the
 * user can do about it. Shown while the plan runs, and under the blocked banner for the steps it does not already show.
 */
function ParkedBanner({ plan, skipId, onInspect }: { plan: LivePlan; skipId: number | null; onInspect: (id: number) => void }) {
  const [acting, act] = usePlanAction(plan.id);
  const failures = useMemo(() => stepFailures(plan), [plan]);
  if (plan.id === "demo") return null;
  const parked = plan.steps.filter((step) => step.status === "parked" && step.id !== skipId);
  if (parked.length === 0) return null;
  const waiting = plan.steps.filter((step) => step.status === "pending" && waitingOn(plan.steps, step).length > 0);
  const running = plan.status === "running" || plan.status === "approved";
  return (
    <div className="live-banner warn parked-list" role="status">
      <div className="head">
        <span className="icon">⏸</span>
        <b>PARKED</b>
        <span className="muted">
          {parked.length} step{parked.length === 1 ? "" : "s"} set aside{running ? "; the rest of the plan goes on" : ""}
          {waiting.length > 0 ? ` · waiting on ${parked.length === 1 ? "it" : "them"}: ${waiting.map((step) => `#${step.id}`).join(" ")}` : ""}
        </span>
      </div>
      {parked.map((step) => (
        <div key={step.id} className="parked-row">
          <div className="why">
            <button type="button" className="link" onClick={() => onInspect(step.id)}>
              #{step.id} {step.title}
            </button>{" "}
            <span className="muted">{failures.get(step.id)?.short ?? step.note ?? "parked"}</span>
          </div>
          <div className="actions">
            <button type="button" className="primary" disabled={acting} onClick={() => act("retry", step)} title="A fresh repair ladder for this step; the others are left alone">
              ↻ retry step {step.id}
            </button>
            <button type="button" disabled={acting} onClick={() => act("skip", step)} title="Count this step as done without its check, and go on">
              ⤼ skip step {step.id} and go on
            </button>
          </div>
        </div>
      ))}
    </div>
  );
}
