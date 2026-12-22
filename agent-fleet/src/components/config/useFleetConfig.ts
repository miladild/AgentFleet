import { useMemo, useState } from "react";
import { usePanel } from "../panels/panelStore";
import type { FetchedModel, FleetConfigData } from "@/wire/config";
import type { Tab } from "./configTypes";
import { snapshot, type FleetMessage } from "./fleetConfigModel";
import { useEngineTurnOff } from "./useEngineTurnOff";
import { useFleetEdits } from "./useFleetEdits";
import { useFleetDraftLoad, useFleetFeedback, useFleetOpenEvent, useFleetStatuses } from "./useFleetLoaders";

/** Loads, saves and reloads the fleet configuration for the Config panel, and keeps the panel's open state and tab. */
export function useFleetConfig() {
  const { open, setOpen } = usePanel("config");
  const [tab, setTab] = useState<Tab>("setup");
  const [draft, setDraft] = useState<FleetConfigData | null>(null);
  const [saved, setSaved] = useState<string>("");
  const [message, setMessage] = useState<FleetMessage | null>(null);
  const [triageModels, setTriageModels] = useState<FetchedModel[] | null>(null);

  useFleetOpenEvent(setOpen, setTab, setDraft);
  useFleetDraftLoad({ open, draft, setDraft, setSaved, setMessage });
  const { statuses, loadStatus } = useFleetStatuses(open);
  const feedback = useFleetFeedback(open);
  const { turnOffLines, followTurnOff } = useEngineTurnOff();
  const { saving, save, reloadConfig, contextSaved, setNode } = useFleetEdits({ draft, setDraft, setSaved, setMessage, loadStatus, followTurnOff });

  // The draft is turned into text only when it changes, not on every redraw (a status update, a panel opening).
  const draftSnapshot = useMemo(() => (draft === null ? null : snapshot(draft)), [draft]);
  const dirty = draftSnapshot !== null && draftSnapshot !== saved;
  const fallback = draft?.nodes.find((node) => node.fallback);

  return {
    open, setOpen, tab, setTab, draft, setDraft, saving, message, setMessage, statuses, feedback,
    triageModels, setTriageModels, save, reloadConfig, contextSaved, dirty, fallback, setNode,
    turnOffLines,
  };
}

/** The value useFleetConfig returns, as a named type for the Config panel components that receive it. */
export type FleetConfigState = ReturnType<typeof useFleetConfig>;
