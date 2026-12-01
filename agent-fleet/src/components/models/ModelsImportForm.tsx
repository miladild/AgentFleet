import type { Dispatch, FormEvent, SetStateAction } from "react";
import { clampLabel } from "./modelsPresentation";
import type { Message } from "./modelsTabShared";
import { ImportFileField, ImportFooter, NodeModelFields } from "./ModelsImportFields";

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
        <ImportFileField id="models-results" accept=".jsonl" label="results.jsonl (required)" problem={resultsProblem} onFile={setResultsFile} />
        <ImportFileField id="models-run" accept=".json" label="run.json (optional)" problem={runProblem} onFile={setRunFile} />
        {resultsFile && runFile === null && nodeNames.length > 0 && (
          <NodeModelFields nodeNames={nodeNames} models={models} setModels={setModels} />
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
        <ImportFooter canImport={canImport} importing={importing} message={importMessage} />
      </form>
    </section>
  );
}
