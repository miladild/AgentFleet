import type { ContextActions } from "./useContextActions";
import type { ContextEvent } from "@/wire/context";
import { Button } from "../ui/Button";

function PinnedList({ pinned, onUnpin }: { pinned: ContextEvent[]; onUnpin: (id: number) => void }) {
  if (pinned.length === 0) {
    return <p className="ctx-muted">None yet. The assistant can pin one with record_decision, or you can.</p>;
  }
  return (
    <ul>
      {pinned.map((e) => (
        <li key={e.id}>
          <span className="text-ui-amber">[{String(e.payload.category ?? "decision")}]</span> {String(e.payload.text)}
          {e.payload.reason ? <span className="ctx-muted"> ({String(e.payload.reason)})</span> : null}
          <span className="ctx-muted"> - {e.actor === "user" ? "pinned by you" : "noted by the assistant"}</span>
          <button type="button" onClick={() => onUnpin(e.id)} className="ctx-unpin" title="Stop sending this to agents (the record keeps it)">
            unpin
          </button>
        </li>
      ))}
    </ul>
  );
}

function PinForm({ actions }: { actions: ContextActions }) {
  return (
    <div className="ctx-pin-form">
      <input
        value={actions.text}
        onChange={(e) => actions.setText(e.target.value)}
        placeholder="Pin something every agent must respect..."
        aria-label="Decision or constraint to pin"
        className="ui-input"
      />
      <label className="ctx-check">
        <input type="checkbox" checked={actions.asConstraint} onChange={(e) => actions.setAsConstraint(e.target.checked)} /> constraint
      </label>
      <Button size="sm" onClick={actions.pin}>
        Pin
      </Button>
    </div>
  );
}

/** Shows the decisions and constraints pinned to this chat, with an unpin button for each and a form to pin a new one. */
export function PinnedSection({ pinned, actions }: { pinned: ContextEvent[]; actions: ContextActions }) {
  return (
    <section className="ctx-sec">
      <h3>Pinned decisions and constraints</h3>
      <PinnedList pinned={pinned} onUnpin={actions.unpin} />
      <PinForm actions={actions} />
    </section>
  );
}
