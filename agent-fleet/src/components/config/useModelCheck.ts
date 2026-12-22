import { useState } from "react";
import { fetchModels } from "./configApi";
import type { FetchedModel } from "@/wire/config";

/** Asks a machine which models it has, for the "Check and list models" button. The engine says how the machine lists them. */
export function useModelCheck(url: string, api?: string | null) {
  const [models, setModels] = useState<FetchedModel[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [checking, setChecking] = useState(false);

  async function check() {
    setChecking(true);
    setError(null);
    const result = await fetchModels(url, api);
    setChecking(false);
    if ("error" in result) setError(result.error);
    else setModels(result.models);
  }

  return { models, error, checking, check };
}

/** The value useModelCheck returns, as a named type for the components that show the check. */
export type ModelCheck = ReturnType<typeof useModelCheck>;
