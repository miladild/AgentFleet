import type { FetchedModel } from "@/wire/config";
import { formatSize } from "./configApi";

export function ModelChips({ models, current, onPick }: { models: FetchedModel[]; current: string; onPick: (name: string) => void }) {
  if (models.length === 0) {
    return <p className="text-[11px] text-amber-300">Ollama answers but has no models installed. On that machine: ollama pull &lt;model&gt;</p>;
  }
  return (
    <div className="flex flex-wrap gap-1.5">
      {models.map((m) => (
        <button
          key={m.name}
          type="button"
          onClick={() => onPick(m.name)}
          className={`text-[11px] px-2 py-0.5 rounded-full border font-mono transition-colors ${
            m.name === current || `${current}:latest` === m.name
              ? "bg-emerald-600/20 text-emerald-300 border-emerald-600/40"
              : "bg-neutral-900 text-neutral-400 border-neutral-700 hover:bg-neutral-700"
          }`}
        >
          {m.name}
          {formatSize(m.sizeBytes) && <span className="text-neutral-500"> · {formatSize(m.sizeBytes)}</span>}
        </button>
      ))}
    </div>
  );
}
