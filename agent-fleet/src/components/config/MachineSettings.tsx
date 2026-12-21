import type { FleetConfigNode } from "@/wire/config";
import { NODE_APIS, apiOf, switchAddress } from "../shared/nodeApi";
import { normalizeNodeAddress } from "./configApi";
import { ContextSizeField } from "./ContextSizeField";
import { MachineAttemptField, type AttemptLimitInfo } from "./MachineAttemptField";
import { MachineStyleSettings } from "./MachineStyleSettings";
import { MachineWorkspace } from "./MachineWorkspace";
import { ModelChips } from "./ModelChips";
import type { ModelCheck } from "./useModelCheck";

function AddressField({ node, onChange, modelCheck }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void; modelCheck: ModelCheck }) {
  return (
    <div>
      <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Address</label>
      <div className="flex gap-2">
        <input
          value={node.url}
          onChange={(e) => onChange({ ...node, url: e.target.value })}
          onBlur={() => onChange({ ...node, url: normalizeNodeAddress(node.url, node.api) })}
          placeholder={apiOf(node.api) === "magnitude" ? "http://host:10100/inference/v1" : "http://host:11434/v1"}
          className="flex-1 text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300 font-mono"
        />
        <button
          type="button"
          onClick={modelCheck.check}
          disabled={modelCheck.checking}
          className="shrink-0 text-xs px-2 py-1 rounded bg-neutral-700 text-neutral-200 border border-neutral-600 hover:bg-neutral-600 disabled:opacity-50"
        >
          {modelCheck.checking ? "Checking..." : "Check and list models"}
        </button>
      </div>
      {modelCheck.error && <p className="text-[11px] text-red-400 mt-1">{modelCheck.error}</p>}
    </div>
  );
}

/** Which engine runs this machine's model. Switching moves the address to that engine's port and path on the same computer. */
function EngineField({ node, onChange }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void }) {
  const current = apiOf(node.api);
  const hint = NODE_APIS.find((engine) => engine.value === current)?.hint;
  return (
    <div>
      <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Engine</label>
      <div className="flex items-center gap-2">
        <select
          value={current}
          onChange={(e) => {
            const api = apiOf(e.target.value);
            onChange({ ...node, api: api === "ollama" ? null : api, url: switchAddress(node.url, current, api) });
          }}
          aria-label="Engine"
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          {NODE_APIS.map((engine) => (
            <option key={engine.value} value={engine.value}>
              {engine.label}
            </option>
          ))}
        </select>
        {hint && <span className="text-[11px] text-neutral-600">{hint}</span>}
      </div>
    </div>
  );
}

function ModelAndNoteFields({ node, onChange }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void }) {
  return (
    <div className="flex gap-2">
      <div className="flex-1">
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Model</label>
        <input
          value={node.model}
          onChange={(e) => onChange({ ...node, model: e.target.value })}
          className="w-full text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300 font-mono"
        />
      </div>
      <div className="flex-1">
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Note (for you)</label>
        <input
          value={node.purpose}
          onChange={(e) => onChange({ ...node, purpose: e.target.value })}
          className="w-full text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300"
        />
      </div>
    </div>
  );
}

/** The expanded part of a machine card (opened with Edit): address, model, context size, time per round, style and workspace. */
export function MachineSettings({
  node,
  index,
  defaultContextLength,
  attemptLimit,
  onChange,
  onMeasure,
  modelCheck,
}: {
  node: FleetConfigNode;
  index: number;
  defaultContextLength: number;
  attemptLimit: AttemptLimitInfo;
  onChange: (node: FleetConfigNode) => void;
  onMeasure: () => void;
  modelCheck: ModelCheck;
}) {
  return (
    <div className="space-y-2 pt-1">
      <EngineField node={node} onChange={onChange} />
      <AddressField node={node} onChange={onChange} modelCheck={modelCheck} />
      {modelCheck.models && <ModelChips models={modelCheck.models} current={node.model} onPick={(model) => onChange({ ...node, model })} />}
      <ModelAndNoteFields node={node} onChange={onChange} />
      <ContextSizeField node={node} defaultContextLength={defaultContextLength} onChange={onChange} onMeasure={onMeasure} />
      <MachineAttemptField node={node} index={index} attemptLimit={attemptLimit} onChange={onChange} />
      <MachineStyleSettings node={node} onChange={onChange} />
      <MachineWorkspace node={node} onChange={onChange} />
      <p className="text-[10px] text-neutral-600">Machine {index + 1}</p>
    </div>
  );
}
