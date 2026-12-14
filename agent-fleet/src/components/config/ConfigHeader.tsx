/** The title and the close button at the top of the Config panel. The tabs sit beside the content (ConfigTabs). */
export function ConfigHeader({ onClose }: { onClose: () => void }) {
  return (
    <div className="cfg-head">
      <h2 className="cfg-title">Fleet configuration</h2>
      <button type="button" onClick={onClose} className="ui-btn ui-btn-sm ml-auto">
        Close
      </button>
    </div>
  );
}
