import { useCallback, useState } from "react";
import { getJson } from "../shared/apiClient";
import type { OllamaVersionsReport } from "./ollamaUpdatePresentation";
import { readReport } from "./ollamaVersionsReader";

/** The machines' Ollama versions, read from the backend on demand. */
export function useOllamaVersions() {
  const [report, setReport] = useState<OllamaVersionsReport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await getJson<unknown>("/api/setup/ollama-versions");
      if (!res.ok) throw new Error();
      const answer = readReport(res.data);
      if (!answer) throw new Error();
      setReport(answer);
      setError(null);
    } catch {
      setError("Could not read the Ollama versions from the backend.");
    } finally {
      setLoading(false);
    }
  }, []);

  return { report, error, setError, loading, load };
}
