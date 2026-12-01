import { useState } from "react";
import { DownloadButton } from "../setup/setupApi";
import { roleOf,withRole } from "../shared/visionPresentation";
import { type FetchedModel,type FleetConfigNode } from "./configTypes";
import { fetchModels,normalizeNodeAddress } from "./configApi";
import { NAME_PATTERN,NODE_ROLES,unreachableHint } from "./configConstants";
import { ModelChips } from "./ModelChips";
import { PrepareComputer } from "./PrepareComputer";

export function AddMachine({ nodes, onAdd, saving }: { nodes: FleetConfigNode[]; onAdd: (node: FleetConfigNode) => Promise<boolean>; saving: boolean }) {
  const [address, setAddress] = useState("");
  const [connecting, setConnecting] = useState(false);
  const [models, setModels] = useState<FetchedModel[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [model, setModel] = useState("");
  const [role, setRole] = useState("standard");
  const [name, setName] = useState("");
  const [wanted, setWanted] = useState("qwen2.5-coder:7b");

  const url = normalizeNodeAddress(address);

  function suggestName(): string {
    let n = nodes.length;
    while (nodes.some((node) => node.name === `worker${n}`)) n++;
    return `worker${n}`;
  }

  async function connect() {
    if (!url) return;
    setConnecting(true);
    setError(null);
    setModels(null);
    const result = await fetchModels(url);
    setConnecting(false);
    if ("error" in result) {
      setError(result.error);
      return;
    }
    setModels(result.models);
    setModel(result.models[0]?.name ?? "");
    if (!name) setName(suggestName());
  }

  async function add() {
    const trimmed = name.trim();
    if (!NAME_PATTERN.test(trimmed)) return setError("Name: 1 to 32 lowercase letters, digits or hyphens, for example worker1.");
    if (nodes.some((node) => node.name === trimmed)) return setError(`There is already a machine called ${trimmed}.`);
    if (!model) return setError("Pick the model this machine should serve.");
    if (nodes.some((node) => node.url === url && node.model === model && roleOf(node) === role)) {
      return setError("That machine already serves this model in this role.");
    }
    const hint = NODE_ROLES.find((r) => r.value === role)?.hint ?? "";
    const ok = await onAdd(withRole({ name: trimmed, url, model, purpose: hint, tier: "standard", vision: false, fallback: false, caveman: "off", ponytail: "off" }, role));
    if (ok) {
      setAddress("");
      setModels(null);
      setModel("");
      setName("");
      setError(null);
    }
  }

  return (
    <div className="border border-neutral-700 rounded-md p-3 space-y-2">
      <h4 className="text-xs text-neutral-300">Add a machine</h4>
      <p className="text-[11px] text-neutral-500">
        Any computer on your network running Ollama. Type its address: an IP or name is enough, the port and /v1 are added.
      </p>
      <div className="flex gap-2">
        <input
          value={address}
          onChange={(e) => {
            setAddress(e.target.value);
            setModels(null);
            setError(null);
          }}
          onKeyDown={(e) => e.key === "Enter" && connect()}
          placeholder="worker.example.test"
          className="flex-1 text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
        />
        <button
          type="button"
          onClick={connect}
          disabled={!url || connecting}
          className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50"
        >
          {connecting ? "Connecting..." : "Connect"}
        </button>
      </div>
      {url && address.trim() !== url && <p className="text-[11px] text-neutral-600 font-mono">{url}</p>}

      {models && (
        <div className="space-y-2">
          <p className="text-[11px] text-emerald-400">
            Connected. {models.length > 0 ? "Pick the model this machine should serve, or download another:" : "It has no models yet. Download one onto it:"}
          </p>
          {models.length > 0 && <ModelChips models={models} current={model} onPick={setModel} />}
          <div className="flex flex-wrap items-center gap-2">
            <input
              value={wanted}
              onChange={(e) => setWanted(e.target.value.trim())}
              className="w-48 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
              title="Any model from ollama.com/library"
            />
            <DownloadButton
              compact
              url={url}
              model={wanted}
              label="Download onto it"
              onDone={async () => {
                const result = await fetchModels(url);
                if (!("error" in result)) {
                  setModels(result.models);
                  setModel(result.models.find((m) => m.name === wanted || m.name === `${wanted}:latest`)?.name ?? wanted);
                }
              }}
            />
          </div>
          <div className="flex flex-wrap gap-3 items-end">
            <div>
              <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Name</label>
              <input
                value={name}
                onChange={(e) => setName(e.target.value.toLowerCase())}
                className="w-32 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
              />
            </div>
            <div>
              <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Role</label>
              <select
                value={role}
                onChange={(e) => setRole(e.target.value)}
                className="text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200"
              >
                {NODE_ROLES.map((r) => (
                  <option key={r.value} value={r.value}>
                    {r.label} - {r.hint}
                  </option>
                ))}
              </select>
            </div>
            <button
              type="button"
              onClick={add}
              disabled={saving || !model}
              className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-50"
            >
              {saving ? "Saving..." : "Add and save"}
            </button>
          </div>
        </div>
      )}
      {error && (
        <div className="text-[11px] text-red-300 space-y-0.5">
          <p>{error}</p>
          {models === null && !error.startsWith("Name") && <p className="text-neutral-500">{unreachableHint}</p>}
        </div>
      )}
      <PrepareComputer />
    </div>
  );
}
