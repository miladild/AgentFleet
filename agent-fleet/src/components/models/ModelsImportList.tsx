import type { BenchImport, BenchModels } from "@/wire/models";
import { formatUtcDateTime, pluralize } from "./modelsPresentation";
import type { Message } from "./modelsTabShared";

/** The imports already made, each with its remove control; removing asks first. */
export function ModelsImportList({
  data,
  confirming,
  setConfirming,
  removing,
  removeImport,
  removeMessage,
}: {
  data: BenchModels;
  confirming: string | null;
  setConfirming: (importId: string | null) => void;
  removing: string | null;
  removeImport: (item: BenchImport) => Promise<void>;
  removeMessage: Message | null;
}) {
  return (
    <section aria-labelledby="models-imports-title" className="space-y-2">
      <h3 id="models-imports-title" className="text-xs uppercase tracking-wide text-neutral-500">
        Imports
      </h3>
      {data.imports.length === 0 ? (
        <p className="text-xs text-neutral-500">Nothing imported yet.</p>
      ) : (
        <ul className="space-y-2">
          {data.imports.map((item) => (
            <li key={item.importId} className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs">
              <span className="text-neutral-200">{item.label || "No label"}</span>
              <span className="text-neutral-500">
                {pluralize(item.rows, "run")}, imported {formatUtcDateTime(item.importedAtUtc)}
              </span>
              {confirming === item.importId ? (
                <span className="flex flex-wrap items-center gap-2 text-neutral-300">
                  Remove this import? Its runs leave the counts above. This cannot be undone.
                  <button
                    type="button"
                    disabled={removing !== null}
                    onClick={() => void removeImport(item)}
                    className="rounded-md border border-red-600/40 bg-red-600/20 px-2 py-1 text-red-200 hover:bg-red-600/30 disabled:opacity-50"
                  >
                    {removing === item.importId ? "Removing..." : "Yes, remove"}
                  </button>
                  <button
                    type="button"
                    disabled={removing !== null}
                    onClick={() => setConfirming(null)}
                    className="text-neutral-400 hover:text-neutral-200 disabled:opacity-50"
                  >
                    Cancel
                  </button>
                </span>
              ) : (
                <button type="button" onClick={() => setConfirming(item.importId)} className="text-red-300 hover:text-red-200">
                  Remove
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
      {removeMessage && (
        <p role={removeMessage.error ? "alert" : "status"} className={`text-xs ${removeMessage.error ? "text-red-300" : "text-emerald-300"}`}>
          {removeMessage.text}
        </p>
      )}
    </section>
  );
}
