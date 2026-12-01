import { OLLAMA_BUTTON } from "./ollamaStyles";

export function OllamaVersionsHeader({
  loading,
  checking,
  starting,
  allBlocked,
  onRefresh,
  onCheck,
  onUpdateAll,
}: {
  loading: boolean;
  checking: boolean;
  starting: boolean;
  /** Why "Update all" cannot be used now, or null when it can. */
  allBlocked: string | null;
  onRefresh: () => void;
  onCheck: () => void;
  onUpdateAll: () => void;
}) {
  return (
    <div className="flex flex-wrap items-center gap-2">
      <h3 className="text-xs uppercase tracking-wide text-neutral-500 flex-1">Ollama versions</h3>
      <button type="button" onClick={onRefresh} disabled={loading} className="text-xs text-neutral-400 hover:text-neutral-200 disabled:opacity-50">
        {loading ? "Reading..." : "Refresh"}
      </button>
      <button type="button" onClick={onCheck} disabled={checking} className={OLLAMA_BUTTON}>
        {checking ? "Asking GitHub..." : "Check for updates"}
      </button>
      <button
        type="button"
        onClick={onUpdateAll}
        disabled={starting || allBlocked !== null}
        title={allBlocked ?? "Update every machine that can be updated, one at a time"}
        className={OLLAMA_BUTTON}
      >
        Update all
      </button>
    </div>
  );
}
