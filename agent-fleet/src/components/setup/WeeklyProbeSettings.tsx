"use client";

import { WeeklyProbeToggle, WeeklyWindowFields } from "./WeeklyProbeFields";
import { WeeklyStatusPanel } from "./WeeklyStatusPanel";
import { useWeeklySave, useWeeklyStatus } from "./useWeeklyProbe";
import type { WeeklyProbeConfig } from "./weeklyPresentation";

/**
 * Whether the worker machines are measured once a week, and in which window. The hub is never measured this way, a
 * measurement starts only when nothing else is running, and it compares speed and fit, not coding skill.
 */
export function WeeklyProbeSettings({
  settings,
  onSaved,
}: {
  settings: WeeklyProbeConfig;
  onSaved: (settings: WeeklyProbeConfig, version: string, message: string) => void;
}) {
  const { status, statusError, loadStatus } = useWeeklyStatus();
  const { saving, error, chosen, save } = useWeeklySave(onSaved, loadStatus);
  const shown = chosen ?? settings;

  return (
    <div className="space-y-3">
      <h3 className="text-xs uppercase tracking-wide text-neutral-500">Weekly measurement</h3>
      <div className="space-y-3 border border-neutral-700 rounded-md p-3">
        <WeeklyProbeToggle enabled={shown.enabled} saving={saving} onChange={(enabled) => void save({ ...shown, enabled })} />

        {shown.enabled && <WeeklyWindowFields shown={shown} saving={saving} onChange={(patch) => void save({ ...shown, ...patch })} />}

        {saving && <p className="text-[11px] text-neutral-500">Saving...</p>}
        {error && <p className="text-xs text-red-300">{error}</p>}
      </div>

      <WeeklyStatusPanel status={status} statusError={statusError} />
    </div>
  );
}
