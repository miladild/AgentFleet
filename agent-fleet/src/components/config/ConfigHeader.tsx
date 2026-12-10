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

/** The title, the tab strip and the close button at the top of the Config panel. */
export function ConfigHeader({
  tab,
  setTab,
  machineCount,
  onClose,
}: {
  tab: Tab;
  setTab: (tab: Tab) => void;
  machineCount: number | null;
  onClose: () => void;
}) {
  return (
    <div className="flex items-center gap-4 px-6 pt-5 border-b border-neutral-800">
      <h2 className="text-sm font-medium text-neutral-300 pb-3">Fleet configuration</h2>
      <div className="flex text-xs">
        {TABS.map(([key, label]) => (
          <button
            key={key}
            type="button"
            onClick={() => setTab(key)}
            className={`px-3 pb-3 ${tab === key ? "text-neutral-100 border-b-2 border-sky-400" : "text-neutral-500 hover:text-neutral-300"}`}
          >
            {key === "machines" && machineCount !== null ? `${label} (${machineCount})` : label}
          </button>
        ))}
      </div>
      <button type="button" onClick={onClose} className="ml-auto pb-3 text-neutral-400 hover:text-neutral-100">
        Close
      </button>
    </div>
  );
}
