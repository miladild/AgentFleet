import type { FleetConfigData } from "@/wire/config";
import { automaticText, selectedTestWriter, testWriterChoices, testWriterError, testWriterInEffectText, withTestWriter } from "./testWriterModel";

/** Who writes the tests step of a tests-first plan: the default (automatic), the step's own machine, or one configured machine. */
export function TestWriterSetting({ draft, setDraft }: { draft: FleetConfigData; setDraft: (next: FleetConfigData) => void }) {
  const id = "test-writer";
  const error = testWriterError(draft);
  const hints = [
    "The machine that writes the failing tests first, before the code that makes them pass.",
    automaticText(draft.testWriter),
    testWriterInEffectText(draft.testWriter),
  ];
  const hintIds = hints.map((_, i) => `${id}-hint-${i}`);
  const describedBy = [...hintIds, ...(error ? [`${id}-error`] : [])].join(" ");
  return (
    <section aria-labelledby="test-writer-title" className="space-y-2">
      <h3 id="test-writer-title" className="text-xs uppercase tracking-wide text-neutral-500 mb-1">
        Tests-first plans
      </h3>
      <div>
        <label htmlFor={id} className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">
          Who writes the tests in a tests-first plan
        </label>
        <select
          id={id}
          value={selectedTestWriter(draft)}
          aria-describedby={describedBy}
          aria-invalid={error ? true : undefined}
          onChange={(e) => setDraft(withTestWriter(draft, e.target.value))}
          className={`text-xs px-2 py-1 rounded bg-neutral-900 border text-neutral-200 ${error ? "border-red-500" : "border-neutral-700"}`}
        >
          {testWriterChoices(draft).map((option) => (
            <option key={option.value || "default"} value={option.value}>
              {option.label}
            </option>
          ))}
        </select>
        {hints.map((hint, i) => (
          <p key={hintIds[i]} id={hintIds[i]} className="text-[11px] text-neutral-600 mt-0.5">
            {hint}
          </p>
        ))}
        {error && (
          <p id={`${id}-error`} className="text-[11px] text-red-400 mt-0.5">
            {error}
          </p>
        )}
      </div>
    </section>
  );
}
