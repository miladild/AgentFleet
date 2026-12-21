import type { FleetConfigNode } from "@/wire/config";
import { NODE_APIS, apiOf, switchAddress } from "../shared/nodeApi";

/** Which engine runs this machine's model. Switching moves the address to that engine's port and path on the same computer. */
export function EngineField({ node, onChange }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void }) {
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
