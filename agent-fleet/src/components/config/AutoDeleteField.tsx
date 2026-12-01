import { AUTO_CHOICES } from "./historyModel";

export function AutoDeleteField({
  value,
  saving,
  keepCopies,
  onSelect,
}: {
  value: number;
  saving: boolean;
  keepCopies: number;
  onSelect: (days: number) => void;
}) {
  return (
    <div className="space-y-1.5">
      <label htmlFor="history-auto" className="block text-xs uppercase tracking-wide text-neutral-500">
        Delete chats automatically
      </label>
      <div className="flex items-center gap-3">
        <select
          id="history-auto"
          value={value}
          disabled={saving}
          onChange={(e) => onSelect(Number(e.target.value))}
          className="text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200"
        >
          {AUTO_CHOICES.some(([choice]) => choice === value) ? null : (
            <option value={value}>After {value} days</option>
          )}
          {AUTO_CHOICES.map(([choice, label]) => (
            <option key={choice} value={choice}>
              {label}
            </option>
          ))}
        </select>
        {saving && <span className="text-[11px] text-neutral-500">Saving...</span>}
      </div>
      <p className="text-[11px] text-neutral-500">
        A chat is deleted with its whole record once nothing has happened in it for that long. A chat that a plan still runs
        in, or waits in, is kept. Checked every six hours. Whatever you choose, each chat keeps only its newest{" "}
        {keepCopies} copies of what a model was handed; older copies are removed automatically.
      </p>
    </div>
  );
}
