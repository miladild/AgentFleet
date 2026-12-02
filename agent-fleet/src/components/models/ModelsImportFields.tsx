import type { Dispatch, SetStateAction } from "react";
import type { Notice } from "@/components/shared/messages";
import { modelFor } from "./modelsPresentation";

/** One file picker of the import form, with the problem found in its file. */
export function ImportFileField({
  id,
  accept,
  label,
  problem,
  onFile,
}: {
  id: string;
  accept: string;
  label: string;
  problem: string | null;
  onFile: (file: File | null) => void;
}) {
  return (
    <div className="space-y-1">
      <label htmlFor={id} className="block text-[11px] text-neutral-300">
        {label}
      </label>
      <input id={id} type="file" accept={accept} onChange={(event) => onFile(event.target.files?.[0] ?? null)} className="block text-xs text-neutral-300" />
      {problem && <p role="alert" className="text-[11px] text-red-300">{problem}</p>}
    </div>
  );
}

/** One model box per machine named in the results, for when there is no run file to say which model ran. */
export function NodeModelFields({
  nodeNames,
  models,
  setModels,
}: {
  nodeNames: string[];
  models: Record<string, string>;
  setModels: Dispatch<SetStateAction<Record<string, string>>>;
}) {
  return (
    <fieldset className="space-y-2">
      <legend className="text-[11px] text-neutral-300">Which model did each machine run?</legend>
      {nodeNames.map((node, index) => (
        <div key={node} className="space-y-1">
          <label htmlFor={`models-node-${index}`} className="block text-[11px] text-neutral-400">
            Model on {node}
          </label>
          <input
            id={`models-node-${index}`}
            value={modelFor(models, node)}
            onChange={(event) => {
              const value = event.target.value;
              setModels((current) => ({ ...current, [node]: value }));
            }}
            className="w-full max-w-xs rounded border border-neutral-700 bg-neutral-950 px-2 py-1 font-mono text-xs text-neutral-200"
          />
        </div>
      ))}
    </fieldset>
  );
}

/** The button that imports the batch, and the message of the last import. */
export function ImportFooter({
  canImport,
  importing,
  message,
}: {
  canImport: boolean;
  importing: boolean;
  message: Notice | null;
}) {
  return (
    <div className="flex flex-wrap items-center gap-3">
      <button
        type="submit"
        disabled={!canImport}
        className="rounded-md border border-emerald-600/40 bg-emerald-600/20 px-3 py-1.5 text-xs text-emerald-300 hover:bg-emerald-600/30 disabled:opacity-50"
      >
        {importing ? "Importing..." : "Import"}
      </button>
      {message && (
        <p role={message.error ? "alert" : "status"} className={`text-xs ${message.error ? "text-red-300" : "text-emerald-300"}`}>
          {message.text}
        </p>
      )}
    </div>
  );
}
