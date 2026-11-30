"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import {
  importBody,
  importFileProblem,
  importSummary,
  modelFor,
  nodeNamesFromResults,
  pluralize,
  type BenchImport,
  type BenchImportResult,
  type BenchModels,
} from "./modelsPresentation";
import { ModelsCountsTable } from "./ModelsCountsTable";
import { ModelsImportForm } from "./ModelsImportForm";
import { ModelsImportList } from "./ModelsImportList";
import { readJson, type Message } from "./modelsTabShared";

/** Benchmark counts by machine and model, and the import of a finished batch. Counts only: nothing here ranks models. */
export function ModelsTab() {
  const [data, setData] = useState<BenchModels | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [resultsFile, setResultsFile] = useState<File | null>(null);
  const [runFile, setRunFile] = useState<File | null>(null);
  const [label, setLabel] = useState("");
  const [nodeNames, setNodeNames] = useState<string[]>([]);
  const [models, setModels] = useState<Record<string, string>>({});
  const [importing, setImporting] = useState(false);
  const [importMessage, setImportMessage] = useState<Message | null>(null);
  const [formKey, setFormKey] = useState(0);
  const [confirming, setConfirming] = useState<string | null>(null);
  const [removing, setRemoving] = useState<string | null>(null);
  const [removeMessage, setRemoveMessage] = useState<Message | null>(null);

  const load = useCallback(async () => {
    try {
      const response = await fetch("/api/lab/models", { cache: "no-store" });
      const answer = await readJson<Partial<BenchModels> & { error?: string }>(response);
      if (!response.ok || !answer) {
        setLoadError(answer?.error ?? "Could not read the counts from the backend.");
        return;
      }
      setData({
        days: answer.days ?? null,
        groups: Array.isArray(answer.groups) ? answer.groups : [],
        imports: Array.isArray(answer.imports) ? answer.imports : [],
      });
      setLoadError(null);
    } catch {
      setLoadError("Could not reach the backend.");
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  // The machines named in the results file decide which model boxes the form shows. Read once per chosen file.
  useEffect(() => {
    let current = true;
    if (!resultsFile || importFileProblem(resultsFile)) {
      setNodeNames([]);
      return;
    }
    resultsFile
      .text()
      .then((text) => {
        if (current) setNodeNames(nodeNamesFromResults(text));
      })
      .catch(() => {
        if (current) setNodeNames([]);
      });
    return () => {
      current = false;
    };
  }, [resultsFile]);

  const resultsProblem = resultsFile ? importFileProblem(resultsFile) : null;
  const runProblem = runFile ? importFileProblem(runFile) : null;
  const missingModel = runFile === null && nodeNames.some((node) => !modelFor(models, node).trim());
  const canImport = resultsFile !== null && resultsProblem === null && runProblem === null && !missingModel && !importing;

  async function importRun(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!resultsFile) return;
    setImporting(true);
    setImportMessage(null);
    try {
      const resultsJsonl = await resultsFile.text();
      const runJson = runFile ? await runFile.text() : null;
      const nodes = nodeNamesFromResults(resultsJsonl);
      const unnamed = runJson === null ? nodes.filter((node) => !modelFor(models, node).trim()) : [];
      if (unnamed.length > 0) {
        setImportMessage({ text: `Say which model ran on ${unnamed.join(", ")}.`, error: true });
        return;
      }
      const response = await fetch("/api/lab/results/import", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify(importBody({ resultsJsonl, runJson, nodes, models, label })),
      });
      const answer = await readJson<BenchImportResult & { error?: string }>(response);
      if (!response.ok || !answer) {
        setImportMessage({ text: answer?.error ?? "The import failed.", error: true });
        return;
      }
      setImportMessage({ text: importSummary(answer), error: false });
      setResultsFile(null);
      setRunFile(null);
      setLabel("");
      setModels({});
      setFormKey((key) => key + 1);
      await load();
    } catch {
      setImportMessage({ text: "Could not reach the backend.", error: true });
    } finally {
      setImporting(false);
    }
  }

  async function removeImport(item: BenchImport) {
    setRemoving(item.importId);
    setRemoveMessage(null);
    try {
      const response = await fetch(`/api/lab/results/${encodeURIComponent(item.importId)}`, { method: "DELETE" });
      const answer = await readJson<{ removed?: number }>(response);
      const removed = answer?.removed;
      if (response.status === 404) {
        setRemoveMessage({ text: "That import is already gone.", error: true });
      } else if (!response.ok || typeof removed !== "number") {
        setRemoveMessage({ text: "The import could not be removed.", error: true });
      } else {
        setRemoveMessage({ text: `Removed ${pluralize(removed, "run")}.`, error: false });
      }
      await load();
    } catch {
      setRemoveMessage({ text: "Could not reach the backend.", error: true });
    } finally {
      setRemoving(null);
      setConfirming(null);
    }
  }

  return (
    <div className="space-y-5">
      <div className="space-y-2 text-xs text-neutral-500">
        <p>
          These are counts of the task runs you imported from benchmark runs, by machine and model: how many runs each machine and model
          did, and how each one ended. They are not a recommendation. Nothing here ranks models, and run times are not shown.
        </p>
        <p>
          Done and correct: the plan finished and its hidden tests passed. A false accept is a plan that said done while its hidden tests
          failed; it is counted on its own and never as done and correct. Parked, timed out and errors count the runs in which a step was
          parked, the run timed out, or an error was recorded. A machine and model with fewer than five runs is marked too few to judge.
        </p>
      </div>

      {loadError && <p className="text-xs text-red-300">{loadError}</p>}

      {data === null ? (
        loadError === null && <p className="text-xs text-neutral-500">Loading...</p>
      ) : data.groups.length === 0 ? (
        <div className="space-y-2 rounded-md border border-neutral-700 p-3 text-xs text-neutral-400">
          <p className="text-neutral-200">No benchmark runs imported yet.</p>
          <p>
            To add some, run a batch as bench/README.md describes, or try one candidate model on one worker with
            scripts/Test-CandidateModel.ps1, then import its results.jsonl below, with its run.json if you have it.
            To see which models each machine has installed, run scripts/Get-FleetModels.ps1 on the hub.
          </p>
        </div>
      ) : (
        <ModelsCountsTable data={data} />
      )}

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
        resultsProblem={resultsProblem}
        runProblem={runProblem}
        canImport={canImport}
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
