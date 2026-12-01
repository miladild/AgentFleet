import { formatGb, pullPercent } from "./modelPullModel";
import { cancelPull } from "./modelPullStore";
import type { ModelPull } from "./setupTypes";

/** A running download: its size progress, a cancel link and a bar. */
export function DownloadProgress({ pull, compact }: { pull: ModelPull; compact: boolean }) {
  const percent = pullPercent(pull);
  return (
    <div className={`space-y-1 ${compact ? "min-w-48" : "min-w-64"}`}>
      <div className="flex items-center justify-between gap-2 text-[11px] text-neutral-400">
        <span className="truncate">
          {pull.total > 0 ? `${formatGb(pull.completed)} of ${formatGb(pull.total)} GB · ${percent}%` : pull.status}
        </span>
        <button type="button" onClick={() => void cancelPull(pull.id)} className="text-neutral-500 hover:text-red-300">
          Cancel
        </button>
      </div>
      <div className="h-1.5 rounded-full bg-neutral-800 overflow-hidden">
        <div className="h-full bg-sky-500 transition-all" style={{ width: `${Math.max(percent, 2)}%` }} />
      </div>
    </div>
  );
}
