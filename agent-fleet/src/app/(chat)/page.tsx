"use client";

import type { ComponentType } from "react";
import { ChatHost } from "@/components/chat/chatHost";
import { ChatFeatures } from "@/components/chatPage/ChatFeatures";
import type { LayoutChoice } from "@/components/layout/layoutModel";
import { useLayout } from "@/components/layout/useLayout";
import { PanelHost } from "@/components/panels/PanelHost";
import { DataSources } from "@/components/parts/DataSources";
import { FocusShell } from "@/components/shells/focus/FocusShell";
import { InboxShell } from "@/components/shells/inbox/InboxShell";
import { WorkbenchShell } from "@/components/shells/workbench/WorkbenchShell";
import { ToolRenderers } from "@/components/toolRenderers/ToolRenderers";
import { ToastHost } from "@/components/ui/toast";

const SHELLS: Record<LayoutChoice, ComponentType> = {
  workbench: WorkbenchShell,
  focus: FocusShell,
  inbox: InboxShell,
};

/**
 * The chat page. The chosen layout places the parts; the chat, the panels and the data they show are mounted here,
 * once, so changing the layout keeps the conversation and whatever was open.
 */
export default function AgentFleetPage() {
  const layout = useLayout();
  // The server cannot know the stored layout, so it draws a placeholder; the stylesheet shapes it by the layout
  // that the head script has already put on <html>, which shows something while the scripts load.
  if (layout === null) {
    return (
      <main className="boot" aria-busy="true" aria-label="Loading">
        <div className="boot-rail" />
        <div className="boot-center">
          <div className="boot-bar" />
          <div className="boot-composer" />
        </div>
        <div className="boot-side" />
      </main>
    );
  }
  const Shell = SHELLS[layout];
  return (
    <>
      <ToolRenderers />
      <ChatFeatures />
      <DataSources />
      <Shell />
      <ChatHost />
      <PanelHost />
      <ToastHost />
    </>
  );
}
