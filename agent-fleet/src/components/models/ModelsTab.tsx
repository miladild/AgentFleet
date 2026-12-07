"use client";

import { useState } from "react";
import type { BenchModels } from "@/wire/models";
import { importFileProblem, modelFor } from "./modelsPresentation";
import { ModelsCountsTable } from "./ModelsCountsTable";
import { ModelsImportForm } from "./ModelsImportForm";
import { ModelsImportList } from "./ModelsImportList";
import { ModelsIntro, NoImportsNote } from "./ModelsNotes";
import { useBenchModels } from "./useBenchModels";
import { useModelsImport } from "./useModelsImport";
import { useRemoveImport } from "./useRemoveImport";
import { useResultNodeNames } from "./useResultNodeNames";

/** Benchmark counts by machine and model, and the import of a finished batch. Counts only: nothing here ranks models. */
export function ModelsTab() {
  const { data, loadError, load } = useBenchModels();
  const [resultsFile, setResultsFile] = useState<File | null>(null);
  const [runFile, setRunFile] = useState<File | null>(null);
  const [label, setLabel] = useState("");
  const [models, setModels] = useState<Record<string, string>>({});
  const [formKey, setFormKey] = useState(0);
  const nodeNames = useResultNodeNames(resultsFile);
  const { importing, importMessage, importRun } = useModelsImport({
    resultsFile,
    runFile,
    models,
    label,
    load,
    onImported: () => {
      setResultsFile(null);
      setRunFile(null);
      setLabel("");
      setModels({});
      setFormKey((key) => key + 1);
    },
  });
  const { confirming, setConfirming, removing, removeMessage, removeImport } = useRemoveImport(load);
  const checks = importChecks({ resultsFile, runFile, nodeNames, models, importing });

  return (
    <div className="space-y-5">
      <ModelsIntro />

      {loadError && <p className="text-xs text-red-300">{loadError}</p>}

      <ModelsCounts data={data} loadError={loadError} />

      <ModelsImportForm
        resultsFile={resultsFile}
        runFile={runFile}
        nodeNames={nodeNames}
        models={models}
        setModels={setModels}
        label={label}
        setLabel={setLabel}
        formKey={formKey}
        importing={importing}
        importMessage={importMessage}
        resultsProblem={checks.resultsProblem}
        runProblem={checks.runProblem}
        canImport={checks.canImport}
        importRun={importRun}
        setResultsFile={setResultsFile}
        setRunFile={setRunFile}
      />

      {data && (
        <ModelsImportList
          data={data}
          confirming={confirming}
          setConfirming={setConfirming}
          removing={removing}
          removeImport={removeImport}
          removeMessage={removeMessage}
        />
      )}
    </div>
  );
}

/** The problem with each chosen file, and whether the batch can be imported now. */
function importChecks({
  resultsFile,
  runFile,
  nodeNames,
  models,
  importing,
}: {
  resultsFile: File | null;
  runFile: File | null;
  nodeNames: string[];
  models: Record<string, string>;
  importing: boolean;
}) {
  const resultsProblem = resultsFile ? importFileProblem(resultsFile) : null;
  const runProblem = runFile ? importFileProblem(runFile) : null;
  const missingModel = runFile === null && nodeNames.some((node) => !modelFor(models, node).trim());
  const canImport = resultsFile !== null && resultsProblem === null && runProblem === null && !missingModel && !importing;
  return { resultsProblem, runProblem, canImport };
}

/** The counts table, or the note that nothing is imported yet, or the loading line while the counts are read. */
function ModelsCounts({ data, loadError }: { data: BenchModels | null; loadError: string | null }) {
  if (data === null) return loadError === null ? <p className="text-xs text-neutral-500">Loading...</p> : null;
  if (data.groups.length === 0) return <NoImportsNote />;
  return <ModelsCountsTable data={data} />;
}
