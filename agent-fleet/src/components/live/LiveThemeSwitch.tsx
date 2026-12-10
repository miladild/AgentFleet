import { asLiveTheme, LIVE_THEMES } from "./liveTheme";
import { useLiveTheme } from "./useLiveTheme";

/** A small picker in the top bar for the look of the live view; the choice is kept in this browser. */
export function LiveThemeSwitch() {
  const [theme, choose] = useLiveTheme();
  return (
    <label className="mod live-theme" title="Look of the live view">
      <span aria-hidden="true">◐</span>
      <select aria-label="Theme" value={theme} onChange={(event) => choose(asLiveTheme(event.target.value))}>
        {LIVE_THEMES.map((item) => (
          <option key={item.id} value={item.id}>{item.label}</option>
        ))}
      </select>
    </label>
  );
}
