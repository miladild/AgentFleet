import type { Artifact, ContextEvent, Delivery } from "@/wire/context";
import { describe, KIND_STYLE } from "./contextModel";
import { formatTime } from "@/components/shared/textFormat";
import { Pill } from "../ui/Badge";

/** Lists the files that earlier work recorded, each marked missing, changed or same against the hash saved at the time. */
export function FilesSection({ artifacts }: { artifacts: Artifact[] }) {
  return (
    <section className="ctx-sec">
      <h3>Files earlier work recorded</h3>
      <ul>
        {artifacts.map((a) => (
          <li key={a.id} className="ctx-row">
            <Pill tone={!a.exists ? "red" : a.matchesRecordedHash ? "green" : "amber"}>
              {!a.exists ? "missing" : a.matchesRecordedHash ? "same" : "CHANGED"}
            </Pill>
            <span className="ctx-mono break-all">
              {a.path} v{a.version}
            </span>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Lists what agents actually received, newest first, with each payload expandable so its exact text can be checked. */
export function DeliveriesSection({ deliveries }: { deliveries: Delivery[] }) {
  return (
    <section className="ctx-sec ctx-deliveries">
      <h3>What agents actually received</h3>
      <ul>
        {[...deliveries].reverse().map((d) => (
          <li key={d.id}>
            <details>
              <summary>
                {formatTime(d.atUtc)} - {d.node ?? "?"} - {d.payload.supplemental ? "additional note" : `${d.payload.eventIds?.length ?? 0} events`}
              </summary>
              <pre className="ctx-pre mt-1">{d.payload.text}</pre>
            </details>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Lists the latest events of the chat's record, newest first, one line each. */
export function TimelineSection({ recentEvents }: { recentEvents: ContextEvent[] }) {
  return (
    <section className="ctx-sec">
      <h3>Timeline (latest {recentEvents.length})</h3>
      <div className="ctx-timeline">
        {[...recentEvents].reverse().map((e) => (
          <div key={e.id} className="ctx-event">
            <span className="ctx-time">{formatTime(e.atUtc)}</span>
            <span className="min-w-0">
              <span className={KIND_STYLE[e.kind] ?? "text-ui-text"}>{e.kind}</span>
              {e.node && <span className="text-ui-muted"> [{e.node}]</span>}{" "}
              <span className="ctx-event-text">{describe(e)}</span>
            </span>
          </div>
        ))}
      </div>
    </section>
  );
}
