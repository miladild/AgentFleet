import { cleanupButtonLabel } from "./historyModel";

export function CleanupButtons({
  count,
  confirming,
  deleting,
  onPress,
  onCancel,
}: {
  count: number;
  confirming: boolean;
  deleting: boolean;
  onPress: () => void;
  onCancel: () => void;
}) {
  return (
    <div className="flex items-center gap-2">
      <button
        type="button"
        disabled={deleting}
        onClick={onPress}
        className={`text-xs px-3 py-1.5 rounded-md border disabled:opacity-50 ${
          confirming
            ? "bg-red-600/30 text-red-200 border-red-500/60 hover:bg-red-600/40"
            : "bg-red-600/10 text-red-300 border-red-600/40 hover:bg-red-600/20"
        }`}
      >
        {cleanupButtonLabel(count, confirming, deleting)}
      </button>
      {confirming && !deleting && (
        <button type="button" onClick={onCancel} className="text-[11px] text-neutral-400 hover:text-neutral-200">
          Cancel
        </button>
      )}
    </div>
  );
}
