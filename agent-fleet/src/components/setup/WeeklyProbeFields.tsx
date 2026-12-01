import type { WeeklyProbeConfig } from "./weeklyPresentation";
import { startHourLabel, windowLengthLabel } from "./weeklyPresentation";

const DAYS: [string, string][] = [
  ["sunday", "Sunday"],
  ["monday", "Monday"],
  ["tuesday", "Tuesday"],
  ["wednesday", "Wednesday"],
  ["thursday", "Thursday"],
  ["friday", "Friday"],
  ["saturday", "Saturday"],
];

const START_HOURS = Array.from({ length: 24 }, (_, hour) => hour);
const WINDOW_HOURS = Array.from({ length: 12 }, (_, index) => index + 1);

const SELECT_CLASS = "text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200";

/** The on and off switch for the weekly measurement, with what it does. */
export function WeeklyProbeToggle({ enabled, saving, onChange }: { enabled: boolean; saving: boolean; onChange: (enabled: boolean) => void }) {
  return (
    <label className="flex items-start gap-3 text-sm text-neutral-200">
      <input type="checkbox" checked={enabled} disabled={saving} onChange={(e) => onChange(e.target.checked)} className="mt-0.5" />
      <span>
        Measure the workers once a week
        <span className="block text-[11px] text-neutral-500 mt-1">
          Workers only, never the hub. The measurement runs inside the window below, one machine at a time, and only when no
          plan or other measurement is running and no model is loaded on that machine. It compares speed and fit, not coding
          skill. A machine whose speed or fit got worse since its last measurement is shown in the status below. Off by default.
        </span>
      </span>
    </label>
  );
}

/** The day, start hour and length of the window, shown while the measurement is on. */
export function WeeklyWindowFields({
  shown,
  saving,
  onChange,
}: {
  shown: WeeklyProbeConfig;
  saving: boolean;
  onChange: (patch: Partial<WeeklyProbeConfig>) => void;
}) {
  return (
    <div className="flex flex-wrap items-center gap-3 text-xs text-neutral-300">
      <label htmlFor="weekly-probe-day">Day</label>
      <select id="weekly-probe-day" value={shown.dayOfWeek} disabled={saving} onChange={(e) => onChange({ dayOfWeek: e.target.value })} className={SELECT_CLASS}>
        {DAYS.map(([value, label]) => (
          <option key={value} value={value}>
            {label}
          </option>
        ))}
      </select>

      <label htmlFor="weekly-probe-start">Start hour</label>
      <select id="weekly-probe-start" value={shown.startHour} disabled={saving} onChange={(e) => onChange({ startHour: Number(e.target.value) })} className={SELECT_CLASS}>
        {START_HOURS.map((hour) => (
          <option key={hour} value={hour}>
            {startHourLabel(hour)}
          </option>
        ))}
      </select>

      <label htmlFor="weekly-probe-hours">Window length</label>
      <select id="weekly-probe-hours" value={shown.hours} disabled={saving} onChange={(e) => onChange({ hours: Number(e.target.value) })} className={SELECT_CLASS}>
        {WINDOW_HOURS.map((hours) => (
          <option key={hours} value={hours}>
            {windowLengthLabel(hours)}
          </option>
        ))}
      </select>
    </div>
  );
}
