import { DownloadButton } from "../setup/setupApi";
import { NODE_ROLES, unreachableHint } from "./configConstants";

/** The address box and the Connect button. */
export function MachineAddressRow({
  address,
  url,
  connecting,
  onChange,
  onConnect,
}: {
  address: string;
  url: string;
  connecting: boolean;
  onChange: (value: string) => void;
  onConnect: () => void;
}) {
  return (
    <>
      <div className="flex gap-2">
        <input
          value={address}
          onChange={(e) => onChange(e.target.value)}
          onKeyDown={(e) => e.key === "Enter" && onConnect()}
          placeholder="worker.example.test"
          className="flex-1 text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
        />
        <button
          type="button"
          onClick={onConnect}
          disabled={!url || connecting}
          className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50"
        >
          {connecting ? "Connecting..." : "Connect"}
        </button>
      </div>
      {url && address.trim() !== url && <p className="text-[11px] text-neutral-600 font-mono">{url}</p>}
    </>
  );
}

/** Downloads a model onto the connected machine, then reads the machine's models again. */
export function AddMachineDownload({
  wanted,
  setWanted,
  url,
  onDone,
}: {
  wanted: string;
  setWanted: (value: string) => void;
  url: string;
  onDone: () => Promise<void>;
}) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      <input
        value={wanted}
        onChange={(e) => setWanted(e.target.value.trim())}
        className="w-48 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
        title="Any model from ollama.com/library"
      />
      <DownloadButton compact url={url} model={wanted} label="Download onto it" onDone={onDone} />
    </div>
  );
}

/** The name and role of the machine, and the button that adds it. */
export function AddMachineDetails({
  name,
  setName,
  role,
  setRole,
  saving,
  canAdd,
  onAdd,
}: {
  name: string;
  setName: (value: string) => void;
  role: string;
  setRole: (value: string) => void;
  saving: boolean;
  canAdd: boolean;
  onAdd: () => void;
}) {
  return (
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
        <select value={role} onChange={(e) => setRole(e.target.value)} className="text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200">
          {NODE_ROLES.map((r) => (
            <option key={r.value} value={r.value}>
              {r.label} - {r.hint}
            </option>
          ))}
        </select>
      </div>
      <button
        type="button"
        onClick={onAdd}
        disabled={saving || !canAdd}
        className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-50"
      >
        {saving ? "Saving..." : "Add and save"}
      </button>
    </div>
  );
}

/** The problem with the last action, and the hint about an unreachable address. */
export function MachineError({ error, unreached }: { error: string; unreached: boolean }) {
  return (
    <div className="text-[11px] text-red-300 space-y-0.5">
      <p>{error}</p>
      {unreached && !error.startsWith("Name") && <p className="text-neutral-500">{unreachableHint}</p>}
    </div>
  );
}
