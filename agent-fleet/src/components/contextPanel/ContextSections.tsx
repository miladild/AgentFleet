import { describe, KIND_STYLE, type Artifact, type ContextEvent, type Delivery } from "./contextModel";
import { formatTime } from "@/components/shared/textFormat";

export function FilesSection({ artifacts }: { artifacts: Artifact[] }) {
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">Files earlier work recorded</h3>
      <ul className="space-y-0.5">
        {artifacts.map((a) => (
          <li key={a.id} className="text-[11px] font-mono flex gap-2">
            <span className={!a.exists ? "text-red-400" : a.matchesRecordedHash ? "text-emerald-400" : "text-amber-300"}>
              {!a.exists ? "missing" : a.matchesRecordedHash ? "same" : "CHANGED"}
            </span>
            <span className="text-neutral-400 break-all">
              {a.path} v{a.version}
            </span>
          </li>
        ))}
      </ul>
    </section>
  );
}

export function DeliveriesSection({ deliveries }: { deliveries: Delivery[] }) {
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">What agents actually received</h3>
      <ul className="space-y-1">
        {[...deliveries].reverse().map((d) => (
          <li key={d.id}>
            <details>
              <summary className="cursor-pointer text-[11px] text-neutral-400">
                {formatTime(d.atUtc)} - {d.node ?? "?"} - {d.payload.supplemental ? "additional note" : `${d.payload.eventIds?.length ?? 0} events`}
              </summary>
              <pre className="mt-1 text-[10px] text-neutral-400 whitespace-pre-wrap bg-neutral-950 border border-neutral-800 rounded p-2 max-h-40 overflow-y-auto">
                {d.payload.text}
              </pre>
            </details>
          </li>
        ))}
      </ul>
    </section>
  );
}

export function TimelineSection({ recentEvents }: { recentEvents: ContextEvent[] }) {
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">Timeline (latest {recentEvents.length})</h3>
      <div className="max-h-64 overflow-y-auto space-y-0.5">
        {[...recentEvents].reverse().map((e) => (
          <div key={e.id} className="text-[11px] leading-snug">
            <span className="text-neutral-600">{formatTime(e.atUtc)}</span>{" "}
            <span className={KIND_STYLE[e.kind] ?? "text-neutral-300"}>{e.kind}</span>
            {e.node && <span className="text-neutral-600"> [{e.node}]</span>}{" "}
            <span className="text-neutral-400 break-words">{describe(e)}</span>
          </div>
        ))}
      </div>
    </section>
  );
}
