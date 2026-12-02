import type { ContextActions } from "./useContextActions";
import type { ContextEvent } from "./contextModel";

function PinnedList({ pinned, onUnpin }: { pinned: ContextEvent[]; onUnpin: (id: number) => void }) {
  if (pinned.length === 0) {
    return <p className="text-xs text-neutral-600">None yet. The assistant can pin one with record_decision, or you can.</p>;
  }
  return (
    <ul className="space-y-1">
      {pinned.map((e) => (
        <li key={e.id} className="text-xs text-neutral-300">
          <span className="text-amber-300">[{String(e.payload.category ?? "decision")}]</span> {String(e.payload.text)}
          {e.payload.reason ? <span className="text-neutral-500"> ({String(e.payload.reason)})</span> : null}
          <span className="text-neutral-600"> - {e.actor === "user" ? "pinned by you" : "noted by the assistant"}</span>
          <button
            type="button"
            onClick={() => onUnpin(e.id)}
            className="ml-2 text-neutral-500 hover:text-red-400"
            title="Stop sending this to agents (the record keeps it)"
          >
            unpin
          </button>
        </li>
      ))}
    </ul>
  );
}

function PinForm({ actions }: { actions: ContextActions }) {
  return (
    <div className="mt-2 flex items-center gap-2">
      <input
        value={actions.text}
        onChange={(e) => actions.setText(e.target.value)}
        placeholder="Pin something every agent must respect..."
        className="flex-1 text-xs px-3 py-1.5 rounded-md bg-neutral-950 border border-neutral-800 text-neutral-200 placeholder:text-neutral-600 focus:outline-none focus:border-neutral-600"
      />
      <label className="text-[11px] text-neutral-400 flex items-center gap-1">
        <input type="checkbox" checked={actions.asConstraint} onChange={(e) => actions.setAsConstraint(e.target.checked)} /> constraint
      </label>
      <button type="button" onClick={actions.pin} className="text-xs px-3 py-1.5 rounded-md bg-neutral-800 border border-neutral-700 hover:bg-neutral-700">
        Pin
      </button>
    </div>
  );
}

/** Shows the decisions and constraints pinned to this chat, with an unpin button for each and a form to pin a new one. */
export function PinnedSection({ pinned, actions }: { pinned: ContextEvent[]; actions: ContextActions }) {
  return (
    <section>
      <h3 className="text-[10px] uppercase tracking-wide text-neutral-500 mb-1">Pinned decisions and constraints</h3>
      <PinnedList pinned={pinned} onUnpin={actions.unpin} />
      <PinForm actions={actions} />
    </section>
  );
}
