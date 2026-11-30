import { useCallback,useEffect,useState } from "react";
import { getJson } from "../shared/apiClient";
import { announceFleetChanged } from "../setup/setupApi";
import { usePolling } from "../shared/usePolling";
import { nodesForSave } from "../shared/visionPresentation";
import { type FeedbackCount,type FetchedModel,type FleetConfigData,type FleetConfigNode,type NodeStatus,type Tab } from "./configTypes";

const snapshot = (data: FleetConfigData) => JSON.stringify({ nodes: data.nodes, triageModel: data.triageModel });

/** Loads, saves and reloads the fleet configuration for the Config panel, and keeps the panel's open state and tab. */
export function useFleetConfig() {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<Tab>("setup");
  const [draft, setDraft] = useState<FleetConfigData | null>(null);
  const [saved, setSaved] = useState<string>("");
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState<{ text: string; error: boolean; reload?: boolean } | null>(null);
  const [statuses, setStatuses] = useState<NodeStatus[]>([]);
  const [feedback, setFeedback] = useState<FeedbackCount[]>([]);
  const [triageModels, setTriageModels] = useState<FetchedModel[] | null>(null);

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

  usePolling(loadStatus, 5000, { enabled: open });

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
      const res = await getJson<FleetConfigData>("/api/fleet-config");
      if (!res.ok) throw new Error("Could not reload the configuration.");
      const data = res.data;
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

  return {
    open, setOpen, tab, setTab, draft, setDraft, saving, message, setMessage, statuses, feedback,
    triageModels, setTriageModels, save, reloadConfig, contextSaved, dirty, fallback, setNode,
  };
}
