"use client";

import { ApprovalSettings } from "../approvals/ApprovalSettings";
import { DEFAULT_APPROVAL_CONFIG } from "../approvals/approvalPresentation";
import { HistorySettings } from "./HistorySettings";
import { ModelsTab } from "../models/ModelsTab";
import { SandboxSettings } from "../sandbox/SandboxSettings";
import { SetupSettings } from "../setup/SetupSettings";
import { ToolsSettings } from "../tools/ToolsSettings";
import { type Tab } from "./configTypes";
import { MachineCard } from "./MachineCard";
import { AddMachine } from "./AddMachine";
import { RoutingSettings } from "./RoutingSettings";
import { useFleetConfig } from "./useFleetConfig";

/** Fleet configuration: machines, tools and routing. Everything applies when saved; nothing needs a restart. */
export function ConfigPanel() {
  const {
    open, setOpen, tab, setTab, draft, setDraft, saving, message, setMessage, statuses, feedback,
    triageModels, setTriageModels, save, reloadConfig, contextSaved, dirty, fallback, setNode,
  } = useFleetConfig();

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        title="Machines, models, tools and routing"
        className="rounded-full px-4 py-2 text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        Config
      </button>

      {open && (
        <div className="fixed inset-y-0 left-0 right-[420px] z-50 flex items-center justify-center bg-black/60 p-6" onClick={() => setOpen(false)}>
          <div className="bg-neutral-900 text-neutral-100 rounded-lg max-w-3xl w-full max-h-[88vh] flex flex-col" onClick={(e) => e.stopPropagation()}>
            <div className="flex items-center gap-4 px-6 pt-5 border-b border-neutral-800">
              <h2 className="text-sm font-medium text-neutral-300 pb-3">Fleet configuration</h2>
              <div className="flex text-xs">
                {([
                  ["setup", "Setup"],
                  ["machines", `Machines${draft ? ` (${draft.nodes.length})` : ""}`],
                  ["tools", "Tools"],
                  ["sandbox", "Sandbox"],
                  ["routing", "Routing"],
                  ["history", "History"],
                  ["models", "Models"],
                ] as const).map(([key, label]) => (
                  <button
                    key={key}
                    type="button"
                    onClick={() => setTab(key)}
                    className={`px-3 pb-3 ${tab === key ? "text-neutral-100 border-b-2 border-sky-400" : "text-neutral-500 hover:text-neutral-300"}`}
                  >
                    {label}
                  </button>
                ))}
              </div>
              <button type="button" onClick={() => setOpen(false)} className="ml-auto pb-3 text-neutral-400 hover:text-neutral-100">
                Close
              </button>
            </div>

            <div className="flex-1 overflow-y-auto px-6 py-4">
              {tab === "sandbox" ? (
                <SandboxSettings />
              ) : tab === "models" ? (
                <ModelsTab />
              ) : draft === null ? (
                <p className="text-sm text-neutral-500">{message?.text ?? "Loading..."}</p>
              ) : tab === "setup" ? (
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
              ) : tab === "machines" ? (
                <div className="space-y-3">
                  <p className="text-xs text-neutral-500">
                    Each machine runs one model and has a role. The router sends hard work to heavy machines,
                    ordinary work to standard ones, and quick questions to light ones. Changes apply when saved.
                  </p>
                  {draft.nodes.map((node, i) => (
                    <MachineCard
                      key={i}
                      node={node}
                      index={i}
                      status={statuses.find((s) => s.name === node.name)}
                      feedback={feedback.find((f) => f.node === node.name)}
                      version={draft.version}
                      defaultContextLength={draft.defaultContextLength}
                      fallbackNodeName={fallback?.name ?? null}
                      onContextSaved={contextSaved}
                      onReload={() => void reloadConfig()}
                      canRemove={draft.nodes.length > 1 && !node.fallback}
                      onChange={(next) => setNode(i, next)}
                      onRemove={() => setDraft({ ...draft, nodes: draft.nodes.filter((_, j) => j !== i) })}
                      onMakeFallback={() => setDraft({ ...draft, nodes: draft.nodes.map((n, j) => ({ ...n, fallback: j === i })) })}
                    />
                  ))}
                  <AddMachine nodes={draft.nodes} saving={saving} onAdd={(node) => save({ ...draft, nodes: [...draft.nodes, node] })} />
                </div>
              ) : tab === "tools" ? (
                <div className="space-y-6">
                  <ApprovalSettings
                    settings={draft.chatApprovals ?? DEFAULT_APPROVAL_CONFIG}
                    onSaved={(chatApprovals, version, text) => {
                      // The saved snapshot is left as it is (machines and routing model only): taking a new one would mark
                      // machine edits that are still unsaved as saved.
                      setDraft({ ...draft, chatApprovals, version: version || draft.version });
                      setMessage({ text, error: false });
                    }}
                  />
                  <ToolsSettings
                    servers={draft.mcpServers ?? {}}
                    statuses={draft.mcpStatus ?? []}
                    tools={draft.tools}
                    customTools={draft.customTools ?? {}}
                    customStatus={draft.customStatus ?? []}
                    saving={saving}
                    onSave={(mcpServers, tools) => save({ ...draft, mcpServers, tools })}
                    onSaveCustom={(customTools) => save({ ...draft, customTools })}
                    onReload={() => setDraft(null)}
                  />
                </div>
              ) : tab === "history" ? (
                <HistorySettings
                  deleteAfterDays={draft.history?.deleteAfterDays ?? 0}
                  onSaved={(deleteAfterDays, text) => {
                    setDraft({ ...draft, history: { deleteAfterDays } });
                    setMessage({ text, error: false });
                  }}
                />
              ) : (
                <RoutingSettings
                  draft={draft}
                  setDraft={setDraft}
                  fallback={fallback}
                  triageModels={triageModels}
                  setTriageModels={setTriageModels}
                />
              )}
            </div>

            <div className="flex items-center gap-3 px-6 py-3 border-t border-neutral-800">
              {(tab === "machines" || tab === "routing") && (
                <button
                  type="button"
                  onClick={() => draft && save(draft)}
                  disabled={saving || !dirty}
                  className="rounded-full px-4 py-1.5 text-sm font-medium bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 transition-colors disabled:opacity-40"
                >
                  {saving ? "Saving..." : dirty ? "Save" : "Saved"}
                </button>
              )}
              {message ? (
                <>
                  <span className={`text-xs ${message.error ? "text-red-300" : "text-neutral-400"}`}>{message.text}</span>
                  {message.reload && <button type="button" onClick={() => void reloadConfig()} className="text-xs text-sky-300 hover:underline">Reload</button>}
                </>
              ) : (
                <span className="text-xs text-neutral-600">Everything here applies as soon as it is saved. No restart.</span>
              )}
              {dirty && !(tab === "machines" || tab === "routing") && <span className="ml-auto text-[11px] text-amber-300">Unsaved machine changes: see the Machines tab.</span>}
            </div>
          </div>
        </div>
      )}
    </>
  );
}
