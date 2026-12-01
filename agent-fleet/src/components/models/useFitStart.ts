import { useCallback, useEffect, useState } from "react";
import { sendJson } from "../shared/apiClient";
import { fitStartBody, fitStartNeedsConfirmation } from "./fitPresentation";

type FitStartOptions = {
  nodeName: string;
  isHub: boolean;
  unavailableReason: string | null;
  measureSignal: number;
  onOpenChange: (open: boolean) => void;
  setJobId: (id: string) => void;
  refreshJob: (id: string) => Promise<void>;
  setLoadError: (message: string | null) => void;
};

/** Starts a measurement, asking first for the hub, and starts one whenever the measure signal is raised. */
export function useFitStart({
  nodeName,
  isHub,
  unavailableReason,
  measureSignal,
  onOpenChange,
  setJobId,
  refreshJob,
  setLoadError,
}: FitStartOptions) {
  const [confirming, setConfirming] = useState(false);
  const [starting, setStarting] = useState(false);
  const [startError, setStartError] = useState<string | null>(null);

  const start = useCallback(async (confirmedHub = false) => {
    setStartError(null);
    setLoadError(null);
    setConfirming(false);
    setStarting(true);
    onOpenChange(true);
    try {
      const response = await sendJson("/api/lab/fit", "POST", fitStartBody(nodeName, confirmedHub));
      const data = await response.json().catch(() => ({}));
      if (!response.ok) {
        if (fitStartNeedsConfirmation(data)) {
          setConfirming(true);
          return;
        }
        setStartError(data.reason ?? "The measurement could not be started.");
        return;
      }
      setJobId(data.id);
      await refreshJob(data.id);
    } catch {
      setStartError("Could not reach the backend to start a measurement.");
    } finally {
      setStarting(false);
    }
  }, [nodeName, onOpenChange, refreshJob, setJobId, setLoadError]);

  const requestMeasure = useCallback(() => {
    onOpenChange(true);
    if (unavailableReason) return;
    if (isHub) {
      setConfirming(true);
      setStartError(null);
    } else {
      void start(false);
    }
  }, [isHub, onOpenChange, start, unavailableReason]);

  useEffect(() => {
    if (measureSignal > 0) requestMeasure();
  }, [measureSignal, requestMeasure]);

  return { confirming, setConfirming, starting, startError, start, requestMeasure };
}
