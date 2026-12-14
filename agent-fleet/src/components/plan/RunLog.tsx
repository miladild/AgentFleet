import type { PlanRunEvent } from "@/wire/runEvents";
import { EVENT_STYLE } from "./planPresentation";
import { formatTime, kindWords } from "@/components/shared/textFormat";

/** What the plan runner did and when: the answer to "what happened while I was asleep". */
export function RunLog({ planId, events }: { planId: string; events: PlanRunEvent[] }) {
  return (
    <details className="plan-runlog">
      <summary>Run log ({events.length} events)</summary>
      <div className="plan-runlog-body">
        {events.map((e, i) => {
          const ladder = e.rung == null ? "" : ` rung ${e.rung}${e.round == null ? "" : ` round ${e.round}`}`;
          const where = e.stepId == null ? "" : `step ${e.stepId}${e.attempt == null ? "" : `.${e.attempt}`}${ladder}`;
          const via = [e.tier, e.modelNode ?? e.node, e.workspaceNode ? `workspace ${e.workspaceNode}` : null].filter(Boolean).join(" / ");
          return (
            <div key={i} className="plan-ev">
              <span className="plan-ev-time">{formatTime(e.atUtc)}</span>{" "}
              <span className="plan-ev-where">{where}</span>{" "}
              <span className={EVENT_STYLE[e.kind] ?? ""}>{kindWords(e.kind)}</span>
              {via && <span className="plan-ev-via"> ({via})</span>}
              {e.kind === "round-classified" && (
                <span className="plan-ev-via"> (model: {e.model ?? "not recorded"}; context: {e.contextCeiling ?? "not recorded"}; loop guard notes: {e.loopGuardNotes ?? "not recorded"})</span>
              )}
              {e.detail && <div className="plan-ev-detail">{e.detail}</div>}
              {e.checkBefore != null && e.checkAfter != null && (
                <div className="plan-ev-detail">
                  <span className="plan-ev-via">was</span> {e.checkBefore} <span className="plan-ev-via">now</span> {e.checkAfter}
                </div>
              )}
            </div>
          );
        })}
        <a href={`/api/plans/${planId}/report`} target="_blank" rel="noreferrer" className="plan-runlog-report">
          Open the full report
        </a>
      </div>
    </details>
  );
}
