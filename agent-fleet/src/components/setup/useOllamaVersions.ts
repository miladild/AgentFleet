import { useJsonResource } from "../shared/useJsonResource";
import type { OllamaVersionsReport } from "./ollamaUpdatePresentation";
import { readReport } from "./ollamaVersionsReader";

/** The machines' Ollama versions, read from the backend on demand. */
export function useOllamaVersions() {
  const { data, error, setError, loading, load } = useJsonResource<OllamaVersionsReport>("/api/setup/ollama-versions", {
    read: readReport,
    failure: "Could not read the Ollama versions from the backend.",
  });

  return { report: data, error, setError, loading, load };
}
