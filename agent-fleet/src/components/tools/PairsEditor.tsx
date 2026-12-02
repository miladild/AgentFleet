import { looksLikeInlineSecret } from "./mcpCatalog";
import type { Pair } from "./toolsForm";

/** An editor for name and value pairs such as environment variables or headers, with a warning when a value looks like a real secret typed in plain text. */
export function PairsEditor({ label, hint, pairs, onChange }: { label: string; hint: string; pairs: Pair[]; onChange: (pairs: Pair[]) => void }) {
  return (
    <div>
      <div className="flex items-center justify-between">
        <span className="text-[10px] uppercase tracking-wide text-neutral-500">{label}</span>
        <button type="button" onClick={() => onChange([...pairs, { key: "", value: "" }])} className="text-[11px] text-sky-400 hover:underline">
          + add
        </button>
      </div>
      {pairs.length === 0 && <p className="text-[11px] text-neutral-600">{hint}</p>}
      {pairs.map((pair, i) => (
        <div key={i} className="mt-1">
          <div className="flex gap-1">
            <input
              value={pair.key}
              onChange={(e) => onChange(pairs.map((p, j) => (j === i ? { ...p, key: e.target.value } : p)))}
              placeholder="NAME"
              className="w-40 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
            />
            <input
              value={pair.value}
              onChange={(e) => onChange(pairs.map((p, j) => (j === i ? { ...p, value: e.target.value } : p)))}
              placeholder="${env:MY_TOKEN}"
              className="flex-1 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
            />
            <button type="button" onClick={() => onChange(pairs.filter((_, j) => j !== i))} className="px-2 text-neutral-500 hover:text-red-400" title="Remove">
              ×
            </button>
          </div>
          {looksLikeInlineSecret(pair.key, pair.value) && (
            <p className="text-[11px] text-amber-300 mt-0.5">
              This looks like a real secret. It would be saved in fleet.config.json in plain text. Put it in an environment variable
              on the hub and write <code>{"${env:NAME}"}</code> here instead.
            </p>
          )}
        </div>
      ))}
    </div>
  );
}
