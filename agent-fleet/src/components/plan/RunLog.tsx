import type { PlanRunEvent } from "@/wire/runEvents";
import { EVENT_STYLE } from "./planPresentation";
import { formatTime, kindWords } from "@/components/shared/textFormat";

/** What the plan runner did and when: the answer to "what happened while I was asleep". */
export function RunLog({ planId, events }: { planId: string; events: PlanRunEvent[] }) {
  return (
    <details className="group">
      <summary className="cursor-pointer text-[10px] uppercase tracking-wide text-neutral-500 select-none">
        Run log ({events.length} events)
      </summary>
      <div className="mt-1 max-h-72 overflow-y-auto rounded border border-neutral-800 bg-neutral-900/60 p-2 space-y-1">
        {events.map((e, i) => {
          const ladder = e.rung == null ? "" : ` rung ${e.rung}${e.round == null ? "" : ` round ${e.round}`}`;
          const where = e.stepId == null ? "" : `step ${e.stepId}${e.attempt == null ? "" : `.${e.attempt}`}${ladder}`;
          const via = [e.tier, e.modelNode ?? e.node, e.workspaceNode ? `workspace ${e.workspaceNode}` : null].filter(Boolean).join(" / ");
          return (
            <div key={i} className="text-[11px] leading-snug">
              <span className="text-neutral-600">{formatTime(e.atUtc)}</span>{" "}
              <span className="text-neutral-500">{where}</span>{" "}
              <span className={EVENT_STYLE[e.kind] ?? "text-neutral-300"}>{kindWords(e.kind)}</span>
              {via && <span className="text-neutral-600"> ({via})</span>}
              {e.kind === "round-classified" && (
                <span className="text-neutral-600"> (model: {e.model ?? "not recorded"}; context: {e.contextCeiling ?? "not recorded"}; loop guard notes: {e.loopGuardNotes ?? "not recorded"})</span>
              )}
              {e.detail && (
                <div className="font-mono text-[10px] text-neutral-400 whitespace-pre-wrap break-words pl-3 max-h-24 overflow-y-auto">
                  {e.detail}
                </div>
              )}
              {e.checkBefore != null && e.checkAfter != null && (
                <div className="font-mono text-[10px] text-neutral-400 whitespace-pre-wrap break-words pl-3">
                  <span className="text-neutral-600">was</span> {e.checkBefore} <span className="text-neutral-600">now</span> {e.checkAfter}
                </div>
              )}
            </div>
          );
        })}
        <a
          href={`/api/plans/${planId}/report`}
          target="_blank"
          rel="noreferrer"
          className="inline-block pt-1 text-[10px] text-sky-400 hover:underline"
        >
          Open the full report
        </a>
      </div>
    </details>
  );
}
