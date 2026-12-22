import type { TurnOffLine } from "./engineTurnOffModel";
import { draftLimitErrors } from "./runLimitsModel";
import type { FleetConfigState } from "./useFleetConfig";

/** The save button, the message line and the note about unsaved machine changes. */
export function ConfigFooter({ config }: { config: FleetConfigState }) {
  const { tab, draft, saving, dirty, message, save, reloadConfig } = config;
  const onMachinesOrRouting = tab === "machines" || tab === "routing" || tab === "limits";
  // An out-of-range limit is shown at its field; the save waits until it is fixed.
  const limitErrors = draft ? draftLimitErrors(draft) : [];
  return (
    <div className="cfg-foot">
      {onMachinesOrRouting && (
        <button
          type="button"
          onClick={() => draft && save(draft)}
          disabled={saving || !dirty || limitErrors.length > 0}
          title={limitErrors.length > 0 ? limitErrors.join(" ") : undefined}
          className="ui-btn ui-btn-primary ui-btn-sm"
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
      <EngineTurnOffNote lines={config.turnOffLines} />
    </div>
  );
}

const TONE_CLASS: Record<TurnOffLine["tone"], string> = {
  ok: "text-emerald-300",
  muted: "text-neutral-400",
  warn: "text-amber-300",
};

/** What turning off the engines a machine switch left unused did: one line per engine, on its own row under the message. */
function EngineTurnOffNote({ lines }: { lines: TurnOffLine[] }) {
  if (lines.length === 0) return null;
  return (
    <ul role="status" aria-label="Engines turned off after the switch" className="basis-full space-y-0.5 text-xs">
      {lines.map((line, index) => (
        <li key={index} className={TONE_CLASS[line.tone]}>
          {line.text}
        </li>
      ))}
    </ul>
  );
}
