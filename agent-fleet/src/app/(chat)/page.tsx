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
  // The server cannot know the stored layout, so it draws none rather than the wrong one.
  if (layout === null) return <main className="h-screen" aria-busy="true" />;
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
