import type { Tab } from "./configTypes";

const TABS = [
  ["setup", "Setup"],
  ["machines", "Machines"],
  ["tools", "Tools"],
  ["sandbox", "Sandbox"],
  ["routing", "Routing"],
  ["limits", "Run limits"],
  ["history", "History"],
  ["models", "Models"],
  ["appearance", "Appearance"],
] as const;

/** The list of sections of the Config panel: a column beside the content, a row of tabs on narrow windows. */
export function ConfigTabs({
  tab,
  setTab,
  machineCount,
}: {
  tab: Tab;
  setTab: (tab: Tab) => void;
  machineCount: number | null;
}) {
  return (
    <div role="group" aria-label="Configuration sections" className="cfg-tabs">
      {TABS.map(([key, label]) => {
        const selected = tab === key;
        return (
          <button
            key={key}
            type="button"
            onClick={() => setTab(key)}
            aria-current={selected ? "true" : undefined}
            className={`cfg-tab${selected ? " cfg-tab-on" : ""}`}
          >
            {key === "machines" && machineCount !== null ? `${label} (${machineCount})` : label}
          </button>
        );
      })}
    </div>
  );
}
