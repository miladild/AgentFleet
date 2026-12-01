import { DownloadProgress } from "./DownloadProgress";
import { useModelDownload } from "./useModelDownload";

/**
 * Downloads a model onto a machine and shows its progress. Keeps going if the panel is closed; opening it
 * again picks the download back up.
 */
export function DownloadButton({
  url,
  model,
  label,
  sizeGb,
  onDone,
  compact = false,
}: {
  url: string;
  model: string;
  label?: string;
  sizeGb?: number | null;
  onDone?: () => void;
  compact?: boolean;
}) {
  const { pull, error, starting, start } = useModelDownload({ url, model, onDone });

  if (pull?.state === "running") return <DownloadProgress pull={pull} compact={compact} />;

  if (pull?.state === "done") {
    return <span className="text-[11px] text-emerald-400">Downloaded {model}.</span>;
  }

  const failed = pull?.state === "failed" ? pull.error : null;
  return (
    <div className="space-y-1">
      <button
        type="button"
        onClick={start}
        disabled={starting}
        className="text-xs px-3 py-1 rounded-md bg-sky-600/20 text-sky-200 border border-sky-600/40 hover:bg-sky-600/30 disabled:opacity-50"
      >
        {starting ? "Starting..." : (label ?? `Download ${model}`)}
        {sizeGb ? <span className="text-sky-300/70"> ({sizeGb} GB)</span> : null}
      </button>
      {(error || failed) && <p className="text-[11px] text-red-300">{error ?? failed}</p>}
      {pull?.state === "cancelled" && <p className="text-[11px] text-neutral-500">Cancelled. Downloading again continues where it stopped.</p>}
    </div>
  );
}
