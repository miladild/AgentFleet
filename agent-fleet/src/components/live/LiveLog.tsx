import { memo, useLayoutEffect, useMemo, useRef } from "react";
import type { PlanStep } from "@/wire/plan";
import { type LogLine,type StepActivity } from "./useLiveFeed";
import { hhmmss } from "./liveHelpers";

/** A small card that shows a step's status and latest log lines while the pointer rests on the step in the graph. */
export function HoverCard({ step, anchor, log, activity }: { step: PlanStep; anchor: DOMRect; log: LogLine[]; activity: StepActivity | undefined }) {
  const lines = log.filter((line) => line.step === step.id).slice(-8);
  const width = 380;
  const left = anchor.right + 12 + width < window.innerWidth ? anchor.right + 12 : Math.max(10, anchor.left - width - 12);
  const top = Math.min(anchor.top, window.innerHeight - 260);
  return (
    <div className="live-hover" style={{ left, top }}>
      <div style={{ color: "var(--fg)", marginBottom: 6 }}>
        #{step.id} {step.title}
      </div>
      <div style={{ color: "var(--muted)", fontSize: 11, marginBottom: 6 }}>
        {step.status} · model {activity?.node ?? "not routed"}{activity?.workspaceNode ? ` · workspace ${activity.workspaceNode}` : ""} · {activity?.toolCalls ?? 0} tool calls
      </div>
      {lines.length === 0 ? (
        <div style={{ color: "var(--muted)" }}>Nothing yet.</div>
      ) : (
        lines.map((line) => (
          <div key={line.key} className="line">
            <span className="t">{hhmmss(line.at)}</span>
            <span className="x" style={{ color: line.tone === "bad" ? "var(--red)" : line.tone === "good" ? "var(--green)" : undefined }}>
              {line.text}
            </span>
          </div>
        ))
      )}
    </div>
  );
}

type LogRowProps = { line: LogLine; fresh: boolean; color: string };

/** Whether two log rows draw the same thing. The log is rebuilt as new objects on each read, so it compares values. */
function sameRow(a: LogRowProps, b: LogRowProps): boolean {
  return a.fresh === b.fresh && a.color === b.color && a.line.key === b.line.key && a.line.at === b.line.at &&
    a.line.tone === b.line.tone && a.line.node === b.line.node && a.line.step === b.line.step && a.line.text === b.line.text;
}

/**
 * One line of the log. Memoized on its own values: when a read adds lines, only the new ones are drawn, not the
 * hundreds already on screen (each of which also formats its time).
 */
const LogRow = memo(function LogRow({ line, fresh, color }: LogRowProps) {
  return (
    <div className={`line ${line.tone}${fresh ? " fresh" : ""}`} title={line.text}>
      <span className="t">{hhmmss(line.at)}</span>
      <span className="n" style={{ color }}>{line.node ?? "fleet"}</span>
      <span className="s">{line.step === null ? "" : `#${line.step}`}</span>
      <span className="x">{line.text}</span>
    </div>
  );
}, sameRow);

/** The journal-style log panel: lines filtered by step or by errors, auto-scrolling until the reader scrolls up, with new lines animated in. */
export const LogPane = memo(function LogPane({
  log,
  steps,
  filter,
  setFilter,
  colorOf,
  live,
}: {
  log: LogLine[];
  steps: PlanStep[];
  filter: number | "errors" | null;
  setFilter: (value: number | "errors" | null) => void;
  colorOf: (name: string | null | undefined) => string;
  live: boolean;
}) {
  const box = useRef<HTMLDivElement>(null);
  const pinned = useRef(true);
  const seen = useRef<Set<string> | null>(null);
  const shown = useMemo(() => {
    const filtered =
      filter === null ? log : filter === "errors" ? log.filter((line) => line.tone === "bad" || line.tone === "warn") : log.filter((line) => line.step === filter);
    return filtered.slice(-400);
  }, [log, filter]);
  const alerts = useMemo(() => log.filter((line) => line.tone === "bad" || line.tone === "warn").length, [log]);

  // Lines that arrived since the last render slide in; the first screenful does not.
  const fresh = useMemo(() => {
    const result = new Set<string>();
    if (seen.current === null) {
      seen.current = new Set(log.map((line) => line.key));
      return result;
    }
    // Keys are stable (record ids, run-log entries by content), so only the lines held now need remembering.
    const held = new Set<string>();
    for (const line of log) {
      held.add(line.key);
      if (!seen.current.has(line.key)) result.add(line.key);
    }
    seen.current = held;
    return result;
  }, [log]);

  useLayoutEffect(() => {
    const element = box.current;
    if (element && pinned.current) element.scrollTop = element.scrollHeight;
  }, [shown]);

  return (
    <details className="live-tile live-logtile" open>
      <summary className="live-log-summary">
        <b>journalctl</b> <span>-f -u fleet</span>
        <span className="spacer" />
        <span>{log.length} events</span>
        <span className={`live-log-alerts${alerts ? " has-alerts" : ""}`}>{alerts} alert{alerts === 1 ? "" : "s"}</span>
        <span className="live-disclosure" aria-hidden="true">›</span>
      </summary>
      <div className="live-log-body">
        <header className="live-log-tools">
          <span className="live-filter">
            <button type="button" className={filter === null ? "on" : ""} onClick={() => setFilter(null)}>
              all
            </button>
            {steps.map((step) => (
              <button key={step.id} type="button" className={filter === step.id ? "on" : ""} onClick={() => setFilter(filter === step.id ? null : step.id)}>
                #{step.id}
              </button>
            ))}
            <button type="button" className={filter === "errors" ? "on" : ""} onClick={() => setFilter(filter === "errors" ? null : "errors")}>
              errors
            </button>
          </span>
        </header>
        <div
          className="live-log"
          role="log"
          aria-live="off"
          aria-label="Run log"
          ref={box}
          onScroll={(event) => {
            const element = event.currentTarget;
            pinned.current = element.scrollHeight - element.scrollTop - element.clientHeight < 24;
          }}
        >
          {shown.map((line) => (
            <LogRow key={line.key} line={line} fresh={fresh.has(line.key)} color={colorOf(line.node)} />
          ))}
          <div>
            <span className="prompt">❯ </span>
            {live ? <span className="cursor" /> : <span style={{ color: "var(--muted)" }}>the plan has stopped changing</span>}
          </div>
        </div>
      </div>
    </details>
  );
});
