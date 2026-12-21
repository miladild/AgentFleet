import { useCallback, useEffect, useState, type Dispatch, type SetStateAction } from "react";
import { refreshFleetStatus, useFleetStatus } from "../chatPage/fleetStatusStore";
import { getResponse } from "../shared/apiClient";
import type { FeedbackCount, FleetConfigData } from "@/wire/config";
import type { NodeStatus } from "@/wire/live";
import type { Tab } from "./configTypes";
import { snapshot, type FleetMessage } from "./fleetConfigModel";

type DraftState = Dispatch<SetStateAction<FleetConfigData | null>>;

/** Anything on the page can open the panel on a tab (the first-run banner, a check's button). Opening it fetches the draft afresh. */
export function useFleetOpenEvent(setOpen: (open: boolean) => void, setTab: (tab: Tab) => void, setDraft: DraftState) {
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
}

/** Loads the configuration into the draft while the panel is open and no draft is held. */
export function useFleetDraftLoad({
  open,
  draft,
  setDraft,
  setSaved,
  setMessage,
}: {
  open: boolean;
  draft: FleetConfigData | null;
  setDraft: DraftState;
  setSaved: Dispatch<SetStateAction<string>>;
  setMessage: Dispatch<SetStateAction<FleetMessage | null>>;
}) {
  useEffect(() => {
    if (open && draft === null) {
      getResponse("/api/fleet-config")
        .then((res) => res.json())
        .then((data: FleetConfigData) => {
          setDraft(data);
          setSaved(snapshot(data));
        })
        .catch(() => setMessage({ text: "Could not load the configuration from the backend.", error: true }));
    }
  }, [open, draft]);
}

const NO_STATUSES: NodeStatus[] = [];

/**
 * The machines' live status. The page already reads it every few seconds for the header and the machines list, so the
 * panel shows that same poll rather than asking the server again on a timer of its own; opening the panel reads it at
 * once, and `loadStatus` reads it again on request (after a save).
 */
export function useFleetStatuses(open: boolean) {
  const statuses = useFleetStatus()?.nodes ?? NO_STATUSES;

  useEffect(() => {
    if (open) void refreshFleetStatus();
  }, [open]);

  const loadStatus = useCallback(() => void refreshFleetStatus(), []);
  return { statuses, loadStatus };
}

/** The feedback counts, read once each time the panel opens. */
export function useFleetFeedback(open: boolean) {
  const [feedback, setFeedback] = useState<FeedbackCount[]>([]);

  useEffect(() => {
    if (!open) return;
    getResponse("/api/feedback", { cache: "no-store" })
      .then((res) => (res.ok ? res.json() : []))
      .then(setFeedback)
      .catch(() => {});
  }, [open]);

  return feedback;
}
