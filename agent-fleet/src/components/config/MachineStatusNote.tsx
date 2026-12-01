import { DownloadButton } from "../setup/setupApi";
import { TURNED_OFF_HINT, statusTone } from "../shared/visionPresentation";
import type { NodeStatus } from "./configTypes";
import { unreachableHint } from "./configConstants";
import { statusNoteText } from "./machineCardModel";

/** What the last check found, when it was not fine: a turned-off machine, or a warning or failure with a way forward. */
export function MachineStatusNote({ status, model, url }: { status: NodeStatus | undefined; model: string; url: string }) {
  const tone = statusTone(status);
  return (
    <>
      {tone === "off" && <p className="text-[11px] text-neutral-400">{TURNED_OFF_HINT}</p>}
      {status && (tone === "warn" || tone === "down") && (
        <div className="space-y-1">
          <p className="text-[11px] text-amber-300">{statusNoteText(status, model, unreachableHint)}</p>
          {status.reachable && !status.listsModels && <DownloadButton compact url={url} model={model} />}
        </div>
      )}
    </>
  );
}
