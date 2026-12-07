import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import type { OllamaMachine, OllamaVersionsReport } from "@/wire/setup";
import { confirmQuestion } from "./ollamaUpdatePresentation";

type OllamaActionOptions = {
  report: OllamaVersionsReport | null;
  setError: (message: string | null) => void;
  load: () => Promise<void>;
  loadJobs: () => Promise<void>;
};

/** Asks GitHub for the newest release, and starts updates for one machine or all of them after confirmation. */
export function useOllamaActions({ report, setError, load, loadJobs }: OllamaActionOptions) {
  const [checking, setChecking] = useState(false);
  const [starting, setStarting] = useState(false);

  async function check() {
    setChecking(true);
    setError(null);
    try {
      const res = await sendJson("/api/setup/ollama-versions/check", "POST");
      const data = await res.json().catch(() => ({}));
      if (!res.ok) setError(data?.error ?? `HTTP ${res.status}`);
      await load();
    } catch {
      setError(BACKEND_UNREACHABLE);
    } finally {
      setChecking(false);
    }
  }

  async function update(machines: OllamaMachine[], all: boolean) {
    if (!report?.latest) return;
    if (!window.confirm(confirmQuestion(machines, report.latest.version))) return;
    setStarting(true);
    setError(null);
    try {
      const res = await sendJson("/api/setup/ollama-update", "POST", all ? { all: true } : { url: machines[0].url });
      const data = await res.json().catch(() => ({}));
      if (!res.ok) setError(data?.error ?? `HTTP ${res.status}`);
      await loadJobs();
      await load();
    } catch {
      setError(BACKEND_UNREACHABLE);
    } finally {
      setStarting(false);
    }
  }

  return { checking, starting, check, update };
}
