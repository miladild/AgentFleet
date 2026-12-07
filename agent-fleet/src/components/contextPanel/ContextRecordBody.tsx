import type { Delivery, Inspection } from "@/wire/context";
import { short } from "./contextModel";
import { DeliveriesSection, FilesSection, TimelineSection } from "./ContextSections";
import { PinnedSection } from "./PinnedSection";
import type { ContextActions } from "./useContextActions";

type Handoff = Inspection["handoffs"][number];

function ContextSummaryLine({ data }: { data: Inspection }) {
  const diverged = (data.artifacts ?? []).filter((a) => !a.exists || !a.matchesRecordedHash).length;
  return (
    <p className="text-xs text-neutral-500">
      {data.context.messageCount} messages, {data.context.eventCount} recorded events
      {data.latestCheckpoint && <> - last checkpoint: {data.latestCheckpoint.kind}</>}
      {diverged > 0 && <span className="text-red-400"> - {diverged} recorded file(s) changed or missing</span>}
    </p>
  );
}

function HandoffSection({ handoff }: { handoff: Handoff }) {
  const envelope = handoff.envelope;
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">Latest handoff</h3>
      <div className="text-xs text-neutral-300 space-y-0.5">
        <div>
          {envelope.fromAgent ?? "an earlier step"} to {envelope.toAgent ?? "whoever is next"}
        </div>
        <div className="text-neutral-400">Next: {short(envelope.nextAction, 220)}</div>
        <div className="text-neutral-400">Done when: {short(envelope.completionCondition, 160)}</div>
        {envelope.verificationEvidence.map((evidence, i) => (
          <div key={i} className="text-neutral-400">Check: {short(evidence, 220)}</div>
        ))}
        {envelope.completedWork.map((w, i) => (
          <div key={i} className="text-neutral-500">- {short(w, 160)}</div>
        ))}
      </div>
    </section>
  );
}

function NextAgentPreview({ preview }: { preview: Inspection["preview"] }) {
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">
        What the next agent would receive
        {preview.wasTruncated && <span className="text-amber-300"> (cut to fit)</span>}
      </h3>
      {preview.text ? (
        <pre className="text-[11px] text-neutral-300 whitespace-pre-wrap bg-neutral-950 border border-neutral-800 rounded p-2 max-h-48 overflow-y-auto">
          {preview.text}
        </pre>
      ) : (
        <p className="text-xs text-neutral-600">Nothing yet: no pinned decision, handoff, file or check is recorded, so agents get only the conversation.</p>
      )}
    </section>
  );
}

function CompactRow({ latestSummary, note, onCompact }: { latestSummary: Inspection["latestSummary"]; note: string | null; onCompact: () => void }) {
  return (
    <div className="flex items-center gap-3">
      <button type="button" onClick={onCompact} className="text-xs px-3 py-1.5 rounded-md bg-neutral-800 border border-neutral-700 hover:bg-neutral-700">
        Summarise older history
      </button>
      {latestSummary && <span className="text-[11px] text-neutral-500">summary v{latestSummary.version} kept</span>}
      {note && <span className="text-xs text-neutral-400">{note}</span>}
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
