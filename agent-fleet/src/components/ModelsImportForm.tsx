import type { Dispatch, FormEvent, SetStateAction } from "react";
import { clampLabel, modelFor } from "./modelsPresentation";
import type { Message } from "./modelsTabShared";

/** The form that imports a finished batch: the results file, the optional run file, the model of each machine, and a label. */
export function ModelsImportForm({
  resultsFile,
  runFile,
  nodeNames,
  models,
  setModels,
  label,
  setLabel,
  formKey,
  importing,
  importMessage,
  resultsProblem,
  runProblem,
  canImport,
  importRun,
  setResultsFile,
  setRunFile,
}: {
  resultsFile: File | null;
  runFile: File | null;
  nodeNames: string[];
  models: Record<string, string>;
  setModels: Dispatch<SetStateAction<Record<string, string>>>;
  label: string;
  setLabel: (label: string) => void;
  formKey: number;
  importing: boolean;
  importMessage: Message | null;
  resultsProblem: string | null;
  runProblem: string | null;
  canImport: boolean;
  importRun: (event: FormEvent<HTMLFormElement>) => void;
  setResultsFile: (file: File | null) => void;
  setRunFile: (file: File | null) => void;
}) {
  return (
    <section aria-labelledby="models-import-title" className="space-y-3 rounded-md border border-neutral-700 p-3">
      <h3 id="models-import-title" className="text-xs uppercase tracking-wide text-neutral-500">
        Import a benchmark run
      </h3>
      <p className="text-[11px] text-neutral-500">
        Choose results.jsonl from a finished batch. The file is read in this browser and sent once; importing the same file again adds
        nothing. Files over 2 MB are not sent. run.json is optional: without it, say which model each machine ran.
      </p>
      <form key={formKey} onSubmit={importRun} className="space-y-3">
        <div className="space-y-1">
          <label htmlFor="models-results" className="block text-[11px] text-neutral-300">
            results.jsonl (required)
          </label>
          <input
            id="models-results"
            type="file"
            accept=".jsonl"
            onChange={(event) => setResultsFile(event.target.files?.[0] ?? null)}
            className="block text-xs text-neutral-300"
          />
          {resultsProblem && <p role="alert" className="text-[11px] text-red-300">{resultsProblem}</p>}
        </div>
        <div className="space-y-1">
          <label htmlFor="models-run" className="block text-[11px] text-neutral-300">
            run.json (optional)
          </label>
          <input
            id="models-run"
            type="file"
            accept=".json"
            onChange={(event) => setRunFile(event.target.files?.[0] ?? null)}
            className="block text-xs text-neutral-300"
          />
          {runProblem && <p role="alert" className="text-[11px] text-red-300">{runProblem}</p>}
        </div>
        {resultsFile && runFile === null && nodeNames.length > 0 && (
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
        )}
        <div className="space-y-1">
          <label htmlFor="models-label" className="block text-[11px] text-neutral-300">
            Label (optional)
          </label>
          <input
            id="models-label"
            value={label}
            onChange={(event) => setLabel(clampLabel(event.target.value))}
            placeholder="for example standard tier, worker only"
            className="w-full max-w-xs rounded border border-neutral-700 bg-neutral-950 px-2 py-1 text-xs text-neutral-200"
          />
        </div>
        <div className="flex flex-wrap items-center gap-3">
          <button
            type="submit"
            disabled={!canImport}
            className="rounded-md border border-emerald-600/40 bg-emerald-600/20 px-3 py-1.5 text-xs text-emerald-300 hover:bg-emerald-600/30 disabled:opacity-50"
          >
            {importing ? "Importing..." : "Import"}
          </button>
          {importMessage && (
            <p role={importMessage.error ? "alert" : "status"} className={`text-xs ${importMessage.error ? "text-red-300" : "text-emerald-300"}`}>
              {importMessage.text}
            </p>
          )}
        </div>
      </form>
    </section>
  );
}
