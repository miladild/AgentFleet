/** The header of the Context panel: the chat or plan being viewed, a back link when viewing a plan, the JSON export when one is available, and a close button. */
export function ContextHeader({
  viewing,
  threadId,
  exportable,
  onBack,
  onClose,
}: {
  viewing: boolean;
  threadId: string | null | undefined;
  exportable: boolean;
  onBack: () => void;
  onClose: () => void;
}) {
  return (
    <div className="flex items-center justify-between">
      <div>
        <h2 className="text-sm font-medium text-neutral-300">{viewing ? "Context of a plan" : "Context"}</h2>
        <p className="text-[11px] font-mono text-neutral-600">{threadId}</p>
        {viewing && (
          <button type="button" onClick={onBack} className="text-[11px] text-sky-400 hover:underline">
            Back to this chat
          </button>
        )}
      </div>
      <div className="flex items-center gap-4">
        {exportable && (
          <a href={`/api/contexts/${threadId}/export`} target="_blank" rel="noreferrer" className="text-xs text-sky-400 hover:underline">
            Export JSON
          </a>
        )}
        <button type="button" onClick={onClose} className="text-neutral-400 hover:text-neutral-100">
          Close
        </button>
      </div>
    </div>
  );
}
