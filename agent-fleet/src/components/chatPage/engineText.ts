import type { EngineView } from "@/wire/live";

/** Graphics memory is reported in MiB; the machines panel shows it in GB (1024 MiB each), as it does for a machine's card. */
const MIB_PER_GB = 1024;

/** A count the engine gave, or null when it gave none or something that is not a count. */
function count(value: number | null | undefined): number | null {
  return typeof value === "number" && Number.isFinite(value) && value >= 0 ? Math.floor(value) : null;
}

function gb(mib: number): string {
  return (mib / MIB_PER_GB).toFixed(1);
}

/** Who is being answered: "Answering: 1 running, 2 waiting." Waiting is left out when no request waits. */
function busyText(engine: EngineView): string {
  const running = count(engine.running);
  const waiting = count(engine.waiting);
  const parts: string[] = [];
  if (running !== null && running > 0) parts.push(`${running} running`);
  if (waiting !== null && waiting > 0) parts.push(`${waiting} waiting`);
  return parts.length > 0 ? `Answering: ${parts.join(", ")}.` : "Answering a request.";
}

/**
 * What a machine's engine says about its model, in words for the machine's row: whether the model is loaded, loading or answering,
 * then the graphics memory free (only while it is loaded) and the context size when the engine gave them. Null when there is
 * nothing to show: the machine has no engine state, or the engine's status does not say whether the model is loaded.
 */
export function engineText(engine: EngineView | null | undefined): string | null {
  if (!engine) return null;

  let text: string;
  switch (engine.activity) {
    case "unloaded":
      text = "Model not loaded: the first answer waits while it loads.";
      break;
    case "loading":
      text = "Loading its model.";
      break;
    case "idle":
      text = "Model loaded.";
      break;
    case "busy":
      text = busyText(engine);
      break;
    default:
      return null;
  }

  const total = count(engine.gpuTotalMiB);
  const free = count(engine.gpuFreeMiB);
  if (total !== null && total > 0 && free !== null) text += ` Graphics memory free: ${gb(free)} of ${gb(total)} GB.`;

  const context = count(engine.contextLimit);
  if (context !== null && context > 0) text += ` Context up to ${context.toLocaleString("en-US")} tokens.`;

  return text;
}
