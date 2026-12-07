"use client";

import { ChatFeatures } from "@/components/chatPage/ChatFeatures";
import { ConfigPanel } from "@/components/config/ConfigPanel";
import { ContextPanel } from "@/components/contextPanel/ContextPanel";
import { PlansPanel } from "@/components/plan/PlansPanel";
import { ToolRenderers } from "@/components/toolRenderers/ToolRenderers";
import { FleetSidebar } from "@/components/chatPage/FleetSidebar";
import { HelpPanel } from "@/components/chatPage/HelpPanel";
import { LogPanel } from "@/components/chatPage/LogPanel";
import { FleetModeToggle, PlanModeToggle } from "@/components/chatPage/FleetToggles";
import { StatusPanel } from "@/components/chatPage/StatusPanel";
import { ThemeSwitch } from "@/components/theme/ThemeSwitch";

/** The chat page: the chat, its panels and toggles, and the fleet sidebar, laid out on one screen. */
export default function AgentFleetPage() {
  return (
    <main className="h-screen flex items-center justify-center bg-neutral-950 text-neutral-100 relative">
      <ToolRenderers />
      <ChatFeatures />
      <HelpPanel />
      <LogPanel />
      {/* One row for the top buttons, so a button that grows (a badge, a longer label) pushes its neighbours instead of covering them. */}
      <div className="absolute top-4 left-40 flex items-center gap-2">
        <ConfigPanel />
        <PlansPanel />
        <ContextPanel />
        <ThemeSwitch />
      </div>
      <FleetModeToggle />
      <PlanModeToggle />
      <StatusPanel />
      <FleetSidebar />
    </main>
  );
}
