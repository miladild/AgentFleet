import { parseLimitInput } from "./runLimitsModel";

/**
 * A number field for one run limit: a label tied to the input, a placeholder for the value that applies when it is empty,
 * and hint lines (range, what is in effect, an error) that the input announces through aria-describedby.
 */
export function LimitNumberField({
  id,
  label,
  unit,
  value,
  placeholder,
  hints,
  error,
  onChange,
}: {
  id: string;
  label: string;
  unit: string;
  value: number | null | undefined;
  placeholder: string;
  hints: string[];
  error: string | null;
  onChange: (value: number | null) => void;
}) {
  const hintIds = hints.map((_, i) => `${id}-hint-${i}`);
  const errorId = `${id}-error`;
  const describedBy = [...hintIds, ...(error ? [errorId] : [])].join(" ");
  return (
    <div>
      <label htmlFor={id} className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">
        {label} ({unit})
      </label>
      <input
        id={id}
        type="number"
        inputMode="numeric"
        step={1}
        value={value === null || value === undefined || Number.isNaN(value) ? "" : value}
        placeholder={placeholder}
        aria-describedby={describedBy || undefined}
        aria-invalid={error ? true : undefined}
        onChange={(e) => onChange(parseLimitInput(e.target.value))}
        className={`w-40 text-xs px-2 py-1 rounded bg-neutral-900 border text-neutral-200 ${error ? "border-red-500" : "border-neutral-700"}`}
      />
      {hints.map((hint, i) => (
        <p key={hintIds[i]} id={hintIds[i]} className="text-[11px] text-neutral-600 mt-0.5">
          {hint}
        </p>
      ))}
      {error && (
        <p id={errorId} className="text-[11px] text-red-400 mt-0.5">
          {error}
        </p>
      )}
    </div>
  );
}
