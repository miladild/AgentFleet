import { AppearanceSettings } from "./AppearanceSettings";
import { HistorySettings } from "./HistorySettings";
import { ModelsTab } from "../models/ModelsTab";
import { SandboxSettings } from "../sandbox/SandboxSettings";
import { SetupSettings } from "../setup/SetupSettings";
import type { Tab } from "./configTypes";
import { ConfigMachinesTab } from "./ConfigMachinesTab";
import { ConfigToolsTab } from "./ConfigToolsTab";
import { RoutingSettings } from "./RoutingSettings";
import { RunLimitsSettings } from "./RunLimitsSettings";
import type { FleetConfigState } from "./useFleetConfig";

/** The body of the Config panel for the open tab. */
export function ConfigContent({ config }: { config: FleetConfigState }) {
  const { tab, draft, message, setTab, setDraft, setMessage, save } = config;

  if (tab === "sandbox") return <SandboxSettings />;
  if (tab === "models") return <ModelsTab />;
  // Appearance is per browser, so it does not wait for the fleet config to load.
  if (tab === "appearance") return <AppearanceSettings />;
  if (draft === null) return <p className="text-sm text-neutral-500">{message?.text ?? "Loading..."}</p>;

  switch (tab) {
    case "setup":
      return (
        <SetupSettings
          nodes={draft.nodes}
          onOpenTab={(next) => setTab(next as Tab)}
          onUseModel={(nodeName, model) =>
            save({ ...draft, nodes: draft.nodes.map((node) => (node.name === nodeName ? { ...node, model } : node)) })
          }
          weeklyProbe={draft.weeklyProbe ?? { enabled: false, dayOfWeek: "sunday", startHour: 2, hours: 4 }}
          onWeeklySaved={(weeklyProbe, version, text) => {
            // The saved snapshot is left as it is: it covers only the machines and the routing model, and taking a
            // new one here would mark machine edits that are still unsaved as saved.
            setDraft({ ...draft, weeklyProbe, version: version || draft.version });
            setMessage({ text, error: false });
          }}
        />
      );
    case "machines":
      return <ConfigMachinesTab config={config} draft={draft} />;
    case "tools":
      return <ConfigToolsTab config={config} draft={draft} />;
    case "limits":
      return <RunLimitsSettings draft={draft} setDraft={setDraft} />;
    case "history":
      return (
        <HistorySettings
          deleteAfterDays={draft.history?.deleteAfterDays ?? 0}
          onSaved={(deleteAfterDays, text) => {
            setDraft({ ...draft, history: { deleteAfterDays } });
            setMessage({ text, error: false });
          }}
        />
      );
    default:
      return (
        <RoutingSettings
          draft={draft}
          setDraft={setDraft}
          fallback={config.fallback}
          triageModels={config.triageModels}
          setTriageModels={config.setTriageModels}
        />
      );
  }
}
