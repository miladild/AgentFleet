"use client";

import { useCallback, useEffect, useState } from "react";
import { getJson, getResponse } from "../shared/apiClient";
import type { FitLatestResult } from "../models/fitPresentation";
import { isLocalAddress, type NodeLite } from "./setupModel";
import { type SetupReport } from "./setupApi";

/** The fleet's setup checks, read on mount and again whenever the fleet changes. */
export function useSetupReport() {
  const [report, setReport] = useState<SetupReport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const res = await getJson<SetupReport>("/api/setup");
      if (!res.ok) throw new Error();
      const data = res.data;
      setReport(data);
      setError(null);
    } catch {
      setError("Could not reach the backend. If you just started the fleet, give it a few seconds.");
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
    const again = () => void load();
    window.addEventListener("fleet:changed", again);
    return () => window.removeEventListener("fleet:changed", again);
  }, [load]);

  return { report, error, loading, load };
}

/** The machine that is this computer, with its measured fit and the models already downloaded on it. */
export function useSetupLocalMachine(nodes: NodeLite[], report: SetupReport | null) {
  const [measuredFit, setMeasuredFit] = useState<FitLatestResult | null>(null);
  const [installed, setInstalled] = useState<string[] | null>(null);
  const localNode = report ? nodes.find((node) => !node.vision && isLocalAddress(node.url, report)) : undefined;
  const localUrl = localNode?.url;

  useEffect(() => {
    if (!localNode) {
      setMeasuredFit(null);
      return;
    }
    let cancelled = false;
    getJson<FitLatestResult>(`/api/lab/fit/latest?node=${encodeURIComponent(localNode.name)}`)
      .then((res) => !cancelled && setMeasuredFit(res.ok ? res.data : null));
    return () => {
      cancelled = true;
    };
  }, [localNode?.name]);

  // What is already downloaded on this computer's machine, to offer "use it" instead of a download.
  useEffect(() => {
    if (!localUrl) return;
    let cancelled = false;
    getResponse(`/api/fleet-config/models?url=${encodeURIComponent(localUrl)}`)
      .then((res) => (res.ok ? res.json() : null))
      .then((list) => !cancelled && setInstalled(list ? (list.models ?? []).map((m: { name: string }) => m.name) : null))
      .catch(() => !cancelled && setInstalled(null));
    return () => {
      cancelled = true;
    };
  }, [localUrl, report]);

  return { localNode, installed, measuredFit };
}
