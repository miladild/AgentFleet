"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useCallback, useEffect, useState } from "react";
import type { BenchModels } from "./modelsPresentation";
import { readJson } from "./modelsTabShared";
import { getResponse } from "../shared/apiClient";

/** The benchmark counts from the backend: read on mount, and again whenever load() is called. */
export function useBenchModels() {
  const [data, setData] = useState<BenchModels | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const response = await getResponse("/api/lab/models", { cache: "no-store" });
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
      setLoadError(BACKEND_UNREACHABLE);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  return { data, loadError, load };
}
