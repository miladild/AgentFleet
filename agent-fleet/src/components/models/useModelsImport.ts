"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState, type FormEvent } from "react";
import type { BenchImportResult } from "@/wire/models";
import { importBody, importSummary, modelFor, nodeNamesFromResults } from "./modelsPresentation";
import { readJson, type Message } from "./modelsTabShared";
import { sendJson } from "../shared/apiClient";

type ImportInputs = {
  resultsFile: File | null;
  runFile: File | null;
  models: Record<string, string>;
  label: string;
  load: () => Promise<void>;
  /** Clears the form after a successful import. */
  onImported: () => void;
};

/** Imports the chosen results (and run file) as one batch, then reloads the counts. */
export function useModelsImport({ resultsFile, runFile, models, label, load, onImported }: ImportInputs) {
  const [importing, setImporting] = useState(false);
  const [importMessage, setImportMessage] = useState<Message | null>(null);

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
      const response = await sendJson("/api/lab/results/import", "POST", importBody({ resultsJsonl, runJson, nodes, models, label }));
      const answer = await readJson<BenchImportResult & { error?: string }>(response);
      if (!response.ok || !answer) {
        setImportMessage({ text: answer?.error ?? "The import failed.", error: true });
        return;
      }
      setImportMessage({ text: importSummary(answer), error: false });
      onImported();
      await load();
    } catch {
      setImportMessage({ text: BACKEND_UNREACHABLE, error: true });
    } finally {
      setImporting(false);
    }
  }

  return { importing, importMessage, importRun };
}
