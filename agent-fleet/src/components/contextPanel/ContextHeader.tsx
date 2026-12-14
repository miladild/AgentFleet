import { Button, ButtonLink } from "../ui/Button";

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
    <div className="ctx-head">
      <div className="min-w-0">
        <h2 className="ctx-title">{viewing ? "Context of a plan" : "Context"}</h2>
        <p className="ctx-id">{threadId}</p>
        {viewing && (
          <button type="button" onClick={onBack} className="ui-link">
            Back to this chat
          </button>
        )}
      </div>
      <div className="ctx-actions">
        {exportable && (
          <ButtonLink href={`/api/contexts/${threadId}/export`} target="_blank" rel="noreferrer" size="sm" variant="ghost">
            Export JSON
          </ButtonLink>
        )}
        <Button size="sm" variant="ghost" onClick={onClose}>
          Close
        </Button>
      </div>
    </div>
  );
}
