"use client";

import { useCallback,useEffect,useState } from "react";
import { ApprovalSettings } from "./ApprovalSettings";
import { DEFAULT_APPROVAL_CONFIG } from "./approvalPresentation";
import { HistorySettings } from "./HistorySettings";
import { ModelsTab } from "./ModelsTab";
import { SandboxSettings } from "./SandboxSettings";
import { SetupSettings } from "./SetupSettings";
import { ToolsSettings } from "./ToolsSettings";
import { DownloadButton,announceFleetChanged } from "./setupApi";
import { nodesForSave } from "./visionPresentation";
import { type FeedbackCount,type FetchedModel,type FleetConfigData,type FleetConfigNode,type NodeStatus,type Tab } from "./config/configTypes";
import { MachineCard } from "./config/MachineCard";
import { AddMachine } from "./config/AddMachine";
import { fetchModels } from "./config/configApi";
import { ModelChips } from "./config/ModelChips";
export { normalizeNodeAddress } from "./config/configApi";

/** Fleet configuration: machines, tools and routing. Everything applies when saved; nothing needs a restart. */
export function ConfigPanel() {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<Tab>("setup");
  const [draft, setDraft] = useState<FleetConfigData | null>(null);
  const [saved, setSaved] = useState<string>("");
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ text: string; error: boolean; reload?: boolean } | null>(null);
  const [statuses, setStatuses] = useState<NodeStatus[]>([]);
  const [feedback, setFeedback] = useState<FeedbackCount[]>([]);
  const [triageModels, setTriageModels] = useState<FetchedModel[] | null>(null);

  const snapshot = (data: FleetConfigData) => JSON.stringify({ nodes: data.nodes, triageModel: data.triageModel });

  // Anything on the page can open the panel on a tab (the first-run banner, a check's button).
  useEffect(() => {
    function onOpen(event: Event) {
      const wantedTab = (event as CustomEvent<{ tab?: Tab }>).detail?.tab;
      setOpen(true);
      if (wantedTab) setTab(wantedTab);
      setDraft(null);
    }
    window.addEventListener("fleet:open-config", onOpen);
    return () => window.removeEventListener("fleet:open-config", onOpen);
  }, []);

  useEffect(() => {
    if (open && draft === null) {
      fetch("/api/fleet-config")
        .then((res) => res.json())
        .then((data: FleetConfigData) => {
          setDraft(data);
          setSaved(snapshot(data));
        })
        .catch(() => setMessage({ text: "Could not load the configuration from the backend.", error: true }));
    }
  }, [open, draft]);

  const loadStatus = useCallback(() => {
    fetch("/api/fleet-status", { cache: "no-store" })
      .then((res) => res.json())
      .then((data: { nodes?: NodeStatus[] }) => setStatuses(data.nodes ?? []))
      .catch(() => {});
  }, []);

  useEffect(() => {
    if (!open) return;
    loadStatus();
    const timer = setInterval(loadStatus, 5000);
    return () => clearInterval(timer);
  }, [open, loadStatus]);

  useEffect(() => {
    if (!open) return;
    fetch("/api/feedback", { cache: "no-store" })
      .then((res) => (res.ok ? res.json() : []))
      .then(setFeedback)
      .catch(() => {});
  }, [open]);

  async function save(next: FleetConfigData): Promise<boolean> {
    setSaving(true);
    setMessage(null);
    try {
      const res = await fetch("/api/fleet-config", {
        method: "PUT",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({
          triageModel: next.triageModel,
          ifVersion: next.version,
          nodes: nodesForSave(next.nodes),
          tools: Object.fromEntries(Object.entries(next.tools).map(([name, tool]) => [name, tool.enabled])),
          mcpServers: next.mcpServers,
          // Left out when unknown, so the backend keeps what it has.
          customTools: next.customTools,
        }),
      });
      const data = await res.json();
      if (!res.ok) {
        setMessage({ text: data.reason ?? data.error ?? "Save failed.", error: true, reload: res.status === 409 });
        return false;
      }
      const merged: FleetConfigData = {
        version: data.version,
        defaultContextLength: data.defaultContextLength,
        triageModel: data.triageModel,
        nodes: data.nodes,
        tools: data.tools,
        mcpServers: data.mcpServers,
        mcpStatus: data.mcpStatus,
        history: data.history,
        chatApprovals: data.chatApprovals,
        weeklyProbe: data.weeklyProbe,
        customTools: data.customTools,
        customStatus: data.customStatus,
      };
      setDraft(merged);
      setSaved(snapshot(merged));
      setMessage({ text: data.message ?? "Saved.", error: false });
      setTimeout(loadStatus, 1500);
      announceFleetChanged();
      return true;
    } catch {
      setMessage({ text: "Could not reach the backend.", error: true });
      return false;
    } finally {
      setSaving(false);
    }
  }

  async function reloadConfig() {
    try {
      const res = await fetch("/api/fleet-config", { cache: "no-store" });
      if (!res.ok) throw new Error("Could not reload the configuration.");
      const data: FleetConfigData = await res.json();
      setDraft(data);
      setSaved(snapshot(data));
      setMessage({ text: "Settings reloaded.", error: false });
    } catch {
      setMessage({ text: "Could not reload the configuration from the backend.", error: true });
    }
  }

  function contextSaved(nodeName: string, contextLength: number, version: string) {
    if (!draft) return;
    const updated: FleetConfigData = {
      ...draft,
      version,
      nodes: draft.nodes.map((node) => node.name === nodeName ? { ...node, contextLength } : node),
    };
    setDraft(updated);
    setSaved(snapshot(updated));
    setMessage({ text: "Context setting saved.", error: false });
    announceFleetChanged();
  }

  const dirty = draft !== null && snapshot(draft) !== saved;
  const fallback = draft?.nodes.find((node) => node.fallback);

  function setNode(index: number, node: FleetConfigNode) {
    if (!draft) return;
    setDraft({ ...draft, nodes: draft.nodes.map((n, i) => (i === index ? node : n)) });
  }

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
                <div className="space-y-4">
                  <div>
                    <label className="block text-xs uppercase tracking-wide text-neutral-500 mb-1">Routing model</label>
                    <p className="text-xs text-neutral-500 mb-2">
                      A small, fast model that reads each message and picks which machine should answer. It runs on the
                      fallback machine{fallback ? ` (${fallback.name})` : ""}, so it must be installed there. With only one
                      text machine it is not used at all.
                    </p>
                    <div className="flex gap-2">
                      <input
                        value={draft.triageModel}
                        onChange={(e) => setDraft({ ...draft, triageModel: e.target.value })}
                        className="flex-1 text-sm px-3 py-1.5 rounded-md bg-neutral-800 border border-neutral-700 text-neutral-200 font-mono"
                      />
                      {fallback && (
                        <button
                          type="button"
                          onClick={async () => {
                            const result = await fetchModels(fallback.url);
                            setTriageModels("error" in result ? [] : result.models);
                          }}
                          className="shrink-0 text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600"
                        >
                          Models on {fallback.name}
                        </button>
                      )}
                    </div>
                    {triageModels && (
                      <div className="mt-2">
                        <ModelChips models={triageModels} current={draft.triageModel} onPick={(m) => setDraft({ ...draft, triageModel: m })} />
                      </div>
                    )}
                    <p className="text-[11px] text-neutral-600 mt-2">A 1B to 3B model is plenty, for example llama3.2:3b or qwen2.5:1.5b.</p>
                    {fallback && draft.triageModel.trim() && (
                      <div className="mt-2">
                        <DownloadButton compact url={fallback.url} model={draft.triageModel.trim()} label={`Download ${draft.triageModel.trim()} onto ${fallback.name}`} />
                      </div>
                    )}
                  </div>
                  <p className="text-xs text-neutral-500">
                    <strong className="text-neutral-400">Hub mode</strong> (top right) routes unpinned plan steps to the hub when set to Aggressive,
                    and <strong className="text-neutral-400">Plan mode</strong> makes the fleet plan before it changes anything.
                  </p>
                </div>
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
