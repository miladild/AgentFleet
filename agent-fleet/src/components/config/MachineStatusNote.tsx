import { DownloadButton } from "../setup/setupApi";
import { ollamaAddressOf } from "../shared/nodeApi";
import { TURNED_OFF_HINT, statusTone } from "../shared/visionPresentation";
import type { NodeStatus } from "@/wire/live";
import { unreachableHint } from "./configConstants";
import { statusNoteText } from "./machineCardModel";

/**
 * What the last check found, when it was not fine: a turned-off machine, or a warning or failure with a way forward. A missing
 * model is downloaded through Ollama, also for a Magnitude machine, which runs what Ollama downloads.
 */
export function MachineStatusNote({ status, model, url, api }: { status: NodeStatus | undefined; model: string; url: string; api?: string | null }) {
  const tone = statusTone(status);
  return (
    <>
      {tone === "off" && <p className="text-[11px] text-neutral-400">{TURNED_OFF_HINT}</p>}
      {status && (tone === "warn" || tone === "down") && (
        <div className="space-y-1">
          <p className="text-[11px] text-amber-300">{statusNoteText(status, model, unreachableHint)}</p>
          {status.reachable && !status.listsModels && <DownloadButton compact url={ollamaAddressOf(url, api)} model={model} />}
        </div>
      )}
    </>
  );
}
