"use client";

import { HelpSheet } from "../chatPage/HelpPanel";
import { LogsSheet } from "../chatPage/LogPanel";
import { ConfigSheet } from "../config/ConfigPanel";
import { ContextSheet } from "../contextPanel/ContextPanel";
import { MachinesSheet } from "../machines/MachinesSheet";
import { PlansSheet } from "../plan/PlansSheet";

/**
 * Every panel, mounted once by the page whatever the layout, so each keeps what it had (unsaved settings, the open
 * tab) and answers requests to open it. Buttons that open them are placed by the layouts.
 */
export function PanelHost() {
  return (
    <>
      <ConfigSheet />
      <PlansSheet />
      <ContextSheet />
      <HelpSheet />
      <LogsSheet />
      <MachinesSheet />
    </>
  );
}
