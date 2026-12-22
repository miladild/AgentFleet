import { useCallback, useEffect, useRef, useState } from "react";
import { getJson } from "../shared/apiClient";
import {
  ENGINE_TURN_OFF_POLL_LIMIT,
  ENGINE_TURN_OFF_POLL_MS,
  pollStep,
  readTurnOffReport,
  TURN_OFF_STILL_RUNNING,
  turnOffLines,
  type TurnOffLine,
} from "./engineTurnOffModel";

/**
 * Follows the turn-off of unused engines that a save started: shows it while it runs, asks the backend about once a second until
 * it is done, and then shows one line per engine. A newer save, or closing the panel, stops the asking.
 */
export function useEngineTurnOff() {
  const [lines, setLines] = useState<TurnOffLine[]>([]);
  const generation = useRef(0);

  useEffect(() => () => {
    generation.current += 1;
  }, []);

  const follow = useCallback((saved: unknown) => {
    const mine = ++generation.current;
    const report = readTurnOffReport(saved);
    setLines(turnOffLines(report));
    if (report === null || report.state === "done") return;

    const ask = async (attempt: number) => {
      if (generation.current !== mine) return;
      if (attempt >= ENGINE_TURN_OFF_POLL_LIMIT) {
        setLines([TURN_OFF_STILL_RUNNING]);
        return;
      }
      const res = await getJson<{ report?: unknown }>("/api/fleet-config/engine-turn-off", { timeoutMs: 5000 });
      if (generation.current !== mine) return;
      const received = res.ok ? readTurnOffReport(res.data.report) : report;
      const step = pollStep(report.id, received);
      if (step === "done") setLines(turnOffLines(received));
      else if (step === "gone") setLines([]);
      else setTimeout(() => void ask(attempt + 1), ENGINE_TURN_OFF_POLL_MS);
    };
    setTimeout(() => void ask(0), ENGINE_TURN_OFF_POLL_MS);
  }, []);

  return { turnOffLines: lines, followTurnOff: follow };
}
