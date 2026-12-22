import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState, type Dispatch, type SetStateAction } from "react";
import { getJson, sendJson } from "../shared/apiClient";
import { announceFleetChanged } from "../setup/setupApi";
import type { FleetConfigData, FleetConfigNode } from "@/wire/config";
import { configFromSaveResponse, snapshot, toSavePayload, type FleetMessage } from "./fleetConfigModel";

type EditInputs = {
  draft: FleetConfigData | null;
  setDraft: Dispatch<SetStateAction<FleetConfigData | null>>;
  setSaved: Dispatch<SetStateAction<string>>;
  setMessage: Dispatch<SetStateAction<FleetMessage | null>>;
  loadStatus: () => void;
  /** Called with the save's report of the engines its machine switch turns off (null or missing when it turns none off). */
  followTurnOff: (report: unknown) => void;
};

/** Saving, reloading and the single-machine edits of the draft. Each one replaces the draft and its message. */
export function useFleetEdits({ draft, setDraft, setSaved, setMessage, loadStatus, followTurnOff }: EditInputs) {
  const [saving, setSaving] = useState(false);

  async function save(next: FleetConfigData): Promise<boolean> {
    setSaving(true);
    setMessage(null);
    try {
      const res = await sendJson("/api/fleet-config", "PUT", toSavePayload(next));
      const data = await res.json();
      if (!res.ok) {
        setMessage({ text: data.reason ?? data.error ?? "Save failed.", error: true, reload: res.status === 409 });
        return false;
      }
      const merged = configFromSaveResponse(data);
      setDraft(merged);
      setSaved(snapshot(merged));
      setMessage({ text: data.message ?? "Saved.", error: false });
      followTurnOff(data.engineTurnOff);
      setTimeout(loadStatus, 1500);
      announceFleetChanged();
      return true;
    } catch {
      setMessage({ text: BACKEND_UNREACHABLE, error: true });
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
      nodes: draft.nodes.map((node) => (node.name === nodeName ? { ...node, contextLength } : node)),
    };
    setDraft(updated);
    setSaved(snapshot(updated));
    setMessage({ text: "Context setting saved.", error: false });
    announceFleetChanged();
  }

  function setNode(index: number, node: FleetConfigNode) {
    if (!draft) return;
    setDraft({ ...draft, nodes: draft.nodes.map((n, i) => (i === index ? node : n)) });
  }

  return { saving, save, reloadConfig, contextSaved, setNode };
}
