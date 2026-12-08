import { draftLimitErrors } from "./runLimitsModel";
import type { FleetConfigState } from "./useFleetConfig";

/** The save button, the message line and the note about unsaved machine changes. */
export function ConfigFooter({ config }: { config: FleetConfigState }) {
  const { tab, draft, saving, dirty, message, save, reloadConfig } = config;
  const onMachinesOrRouting = tab === "machines" || tab === "routing" || tab === "limits";
  // An out-of-range limit is shown at its field; the save waits until it is fixed.
  const limitErrors = draft ? draftLimitErrors(draft) : [];
  return (
    <div className="flex items-center gap-3 px-6 py-3 border-t border-neutral-800">
      {onMachinesOrRouting && (
        <button
          type="button"
          onClick={() => draft && save(draft)}
          disabled={saving || !dirty || limitErrors.length > 0}
          title={limitErrors.length > 0 ? limitErrors.join(" ") : undefined}
          className="rounded-full px-4 py-1.5 text-sm font-medium bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 transition-colors disabled:opacity-40"
        >
          {saving ? "Saving..." : dirty ? "Save" : "Saved"}
        </button>
      )}
      {onMachinesOrRouting && dirty && limitErrors.length > 0 && (
        <span role="status" className="text-xs text-red-300">
          A limit is out of range: fix the field marked in red to save.
        </span>
      )}
      {message ? (
        <>
          <span className={`text-xs ${message.error ? "text-red-300" : "text-neutral-400"}`}>{message.text}</span>
          {message.reload && <button type="button" onClick={() => void reloadConfig()} className="text-xs text-sky-300 hover:underline">Reload</button>}
        </>
      ) : (
        <span className="text-xs text-neutral-600">Everything here applies as soon as it is saved. No restart.</span>
      )}
      {dirty && !onMachinesOrRouting && <span className="ml-auto text-[11px] text-amber-300">Unsaved changes: see the Machines or Run limits tab.</span>}
    </div>
  );
}
