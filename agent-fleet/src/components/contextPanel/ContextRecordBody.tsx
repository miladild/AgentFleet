import type { Delivery, Inspection } from "@/wire/context";
import { short } from "./contextModel";
import { DeliveriesSection, FilesSection, TimelineSection } from "./ContextSections";
import { PinnedSection } from "./PinnedSection";
import type { ContextActions } from "./useContextActions";
import { Button } from "../ui/Button";

type Handoff = Inspection["handoffs"][number];

function ContextSummaryLine({ data }: { data: Inspection }) {
  const diverged = (data.artifacts ?? []).filter((a) => !a.exists || !a.matchesRecordedHash).length;
  return (
    <p className="ctx-summary">
      {data.context.messageCount} messages, {data.context.eventCount} recorded events
      {data.latestCheckpoint && <> - last checkpoint: {data.latestCheckpoint.kind}</>}
      {diverged > 0 && <span className="text-ui-red"> - {diverged} recorded file(s) changed or missing</span>}
    </p>
  );
}

function HandoffSection({ handoff }: { handoff: Handoff }) {
  const envelope = handoff.envelope;
  return (
    <section className="ctx-sec">
      <h3>Latest handoff</h3>
      <div className="ctx-body">
        <div className="ctx-row">
          {envelope.fromAgent ?? "an earlier step"} to {envelope.toAgent ?? "whoever is next"}
        </div>
        <div className="ctx-muted">Next: {short(envelope.nextAction, 220)}</div>
        <div className="ctx-muted">Done when: {short(envelope.completionCondition, 160)}</div>
        {envelope.verificationEvidence.map((evidence, i) => (
          <div key={i} className="ctx-muted">Check: {short(evidence, 220)}</div>
        ))}
        {envelope.completedWork.map((w, i) => (
          <div key={i} className="ctx-muted">- {short(w, 160)}</div>
        ))}
      </div>
    </section>
  );
}

function NextAgentPreview({ preview }: { preview: Inspection["preview"] }) {
  return (
    <section className="ctx-sec">
      <h3>
        What the next agent would receive
        {preview.wasTruncated && <span className="text-ui-amber"> (cut to fit)</span>}
      </h3>
      {preview.text ? (
        <pre className="ctx-pre">{preview.text}</pre>
      ) : (
        <p className="ctx-muted">Nothing yet: no pinned decision, handoff, file or check is recorded, so agents get only the conversation.</p>
      )}
    </section>
  );
}

function CompactRow({ latestSummary, note, onCompact }: { latestSummary: Inspection["latestSummary"]; note: string | null; onCompact: () => void }) {
  return (
    <div className="ctx-compact">
      <Button size="sm" onClick={onCompact}>
        Summarise older history
      </Button>
      {latestSummary && <span className="text-[11px] text-ui-muted">summary v{latestSummary.version} kept</span>}
      {note && <span className="text-xs text-ui-muted">{note}</span>}
    </div>
  );
}

/** The record of one chat: its summary, pinned decisions, handoff, files, what the next agent gets, and the timeline. */
export function ContextRecordBody({
  data,
  deliveries,
  actions,
}: {
  data: Inspection;
  deliveries: Delivery[];
  actions: ContextActions;
}) {
  return (
    <>
      <ContextSummaryLine data={data} />
      <PinnedSection pinned={data.pinned ?? []} actions={actions} />
      {data.handoffs[0] && <HandoffSection handoff={data.handoffs[0]} />}
      {data.artifacts.length > 0 && <FilesSection artifacts={data.artifacts} />}
      <NextAgentPreview preview={data.preview} />
      {deliveries.length > 0 && <DeliveriesSection deliveries={deliveries} />}
      <TimelineSection recentEvents={data.recentEvents} />
      <CompactRow latestSummary={data.latestSummary} note={actions.note} onCompact={actions.compact} />
    </>
  );
}
