"use client";

import { formatTime } from "../shared/textFormat";
import { cx } from "../ui/cx";
import { useFleetStatus } from "./fleetStatusStore";

/** Which machine took the latest messages, and why. */
export function RecentActivity({ className }: { className?: string }) {
  const status = useFleetStatus();
  if (!status) return null;
  return (
    <section className={cx("fleet-activity", className)} aria-label="Recent activity">
      <h2 className="ui-heading">Recent activity</h2>
      {status.recentActivity.length === 0 ? (
        <p className="text-sm text-ui-muted">Nothing yet.</p>
      ) : (
        <div className="fleet-activity-list">
          {status.recentActivity.map((entry, i) => (
            <div key={i} className="flex justify-between gap-2 text-xs text-ui-muted">
              <span className="capitalize font-semibold text-ui-text">{entry.node}</span>
              <span className="truncate" title={entry.reason}>{entry.reason}</span>
              <span className="tabular-nums">{formatTime(entry.timestampUtc)}</span>
            </div>
          ))}
        </div>
      )}
    </section>
  );
}
