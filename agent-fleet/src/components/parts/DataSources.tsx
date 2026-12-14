"use client";

import { useFleetStatusSource } from "../chatPage/fleetStatusStore";
import { useFleetToggleSource } from "../chatPage/fleetToggleStore";
import { useSessionsSource } from "../chatPage/sessionStore";
import { usePlanInboxSource } from "../plan/planInboxStore";

/** Loads what the parts show, once for the page, so changing the layout or closing a drawer reloads nothing. */
export function DataSources() {
  useSessionsSource();
  useFleetStatusSource();
  useFleetToggleSource();
  usePlanInboxSource();
  return null;
}
