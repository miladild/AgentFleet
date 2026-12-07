import { roleOf, statusTone, withRole } from "../shared/visionPresentation";
import type { FeedbackCount, FleetConfigNode } from "@/wire/config";
import type { NodeStatus } from "@/wire/live";
import { NODE_ROLES } from "./configConstants";
import { machineDotClass, machineDotTitle } from "./machineCardModel";

/** The coloured dot on a machine card, toned from the machine's live status; its title says why. */
export function MachineStatusDot({ status }: { status: NodeStatus | undefined }) {
  const tone = statusTone(status);
  return <span className={`w-2 h-2 rounded-full shrink-0 ${machineDotClass(tone)}`} title={machineDotTitle(status, tone)} />;
}

/** The name, role and model fields of a machine card; the name is kept in lower case to match the fleet's name rule. */
export function MachineNameFields({ node, onChange }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void }) {
  return (
    <>
      <input
        value={node.name}
        onChange={(e) => onChange({ ...node, name: e.target.value.toLowerCase() })}
        aria-label="Name"
        className="w-32 text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-100 font-mono"
      />
      <select
        value={roleOf(node)}
        onChange={(e) => onChange(withRole(node, e.target.value))}
        aria-label="Role"
        className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
      >
        {NODE_ROLES.map((role) => (
          <option key={role.value} value={role.value}>
            {role.label} - {role.hint}
          </option>
        ))}
      </select>
      <span className="text-xs font-mono text-neutral-400 truncate" title={node.model}>
        {node.model || "(no model)"}
      </span>
    </>
  );
}

/** Shows a machine's thumbs up and down counts, and nothing until it has feedback. */
export function FeedbackBadge({ feedback }: { feedback: FeedbackCount | undefined }) {
  if (!feedback || feedback.up + feedback.down === 0) return null;
  return (
    <span className="text-[11px] text-neutral-500 whitespace-nowrap" title="Thumbs up and down on this machine's answers in the chat">
      👍 {feedback.up} · 👎 {feedback.down}
    </span>
  );
}

/** The radio that makes a machine the fallback; it is disabled for a vision machine, which cannot take that role. */
export function FallbackToggle({ node, onMakeFallback }: { node: FleetConfigNode; onMakeFallback: () => void }) {
  return (
    <label
      className={`ml-auto flex items-center gap-1 text-[11px] text-neutral-400 ${node.vision ? "opacity-40" : ""}`}
      title="Answers when routing fails, finishes tool rounds, and stands in when another machine is down. Routing runs on this machine."
    >
      <input type="radio" name="fallback-node" checked={node.fallback} disabled={node.vision} onChange={onMakeFallback} />
      fallback
    </label>
  );
}

/** Opens or closes the edit section of a machine card. */
export function EditToggle({ open, onToggle }: { open: boolean; onToggle: () => void }) {
  return (
    <button type="button" onClick={onToggle} className="text-[11px] text-sky-400 hover:underline">
      {open ? "Less" : "Edit"}
    </button>
  );
}

/** Removes a machine from the fleet; it is disabled when the caller says the fleet must keep this machine, such as when it is the last one. */
export function RemoveMachineButton({ node, canRemove, onRemove }: { node: FleetConfigNode; canRemove: boolean; onRemove: () => void }) {
  return (
    <button
      type="button"
      onClick={onRemove}
      disabled={!canRemove}
      title={node.fallback ? "Make another machine the fallback first" : canRemove ? "Remove this machine" : "A fleet needs at least one machine"}
      className="text-[11px] text-red-400 hover:text-red-300 disabled:opacity-30"
    >
      Remove
    </button>
  );
}
