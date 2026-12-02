/** Asks before a context measurement starts on this computer, since loading the model takes minutes and can slow other apps. */
export function FitConfirmBox({
  model,
  starting,
  onConfirm,
  onDismiss,
}: {
  model: string;
  starting: boolean;
  onConfirm: () => void;
  onDismiss: () => void;
}) {
  return (
    <div className="rounded border border-amber-700/50 bg-amber-950/20 p-2 space-y-1.5">
      <p className="text-[11px] text-amber-100">Loads {model} on this computer. It usually takes a few minutes and stops itself after 20 minutes; graphics-heavy apps may slow down.</p>
      <div className="flex gap-3">
        <button type="button" onClick={onConfirm} disabled={starting} className="text-[11px] text-sky-300 hover:underline">Measure now</button>
        <button type="button" onClick={onDismiss} className="text-[11px] text-neutral-400 hover:underline">Not now</button>
      </div>
    </div>
  );
}
