import { useEffect, useState } from "react";
import { findPull } from "./modelPullModel";
import { sameMachine } from "./machineUrls";
import { startPull, usePulls } from "./modelPullStore";

type ModelDownloadOptions = {
  url: string;
  model: string;
  onDone?: () => void;
};

/** The download of one model on one machine: its latest state, starting it, and the one-time done callback. */
export function useModelDownload({ url, model, onDone }: ModelDownloadOptions) {
  const pull = findPull(usePulls(), model, (pullUrl) => sameMachine(pullUrl, url));
  const [error, setError] = useState<string | null>(null);
  const [starting, setStarting] = useState(false);
  const [reported, setReported] = useState<string | null>(null);

  useEffect(() => {
    if (pull?.state === "done" && reported !== pull.id) {
      setReported(pull.id);
      onDone?.();
    }
  }, [pull, reported, onDone]);

  async function start() {
    setStarting(true);
    setError(await startPull(url, model));
    setStarting(false);
  }

  return { pull, error, starting, start };
}
