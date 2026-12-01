"use client";

import { useEffect, useState } from "react";
import { CommandTools } from "./CommandTools";
import { type CommandToolConfig, type CommandToolStatus } from "./commandToolModel";
import { type McpServerConfig } from "./mcpCatalog";
import { BuiltInTools } from "./BuiltInTools";
import { getResponse } from "../shared/apiClient";
import { McpAddPanel } from "./McpAddPanel";
import { McpServerList } from "./McpServerList";
import { type McpTab } from "./McpTabBar";
import { useMcpCustomForm } from "./useMcpCustomForm";
import { useMcpPaste } from "./useMcpPaste";
import { type McpStatus, type Prerequisites, type ToolConfig } from "./toolsForm";

type Props = {
  servers: Record<string, McpServerConfig>;
  statuses: McpStatus[];
  tools: Record<string, ToolConfig>;
  customTools: Record<string, CommandToolConfig>;
  customStatus: CommandToolStatus[];
  saving: boolean;
  /** Save with these servers and tool switches; tools and MCP servers apply immediately on the backend. */
  onSave: (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
  onSaveCustom: (customTools: Record<string, CommandToolConfig>) => Promise<boolean>;
  /** The backend changed the config itself (an import): load it again. */
  onReload: () => void;
};

/** The Tools part of the Config panel: MCP servers (catalog, custom, paste), their tools, and the built-in tools. */
export function ToolsSettings({ servers, statuses, tools, customTools, customStatus, saving, onSave, onSaveCustom, onReload }: Props) {
  const [tab, setTab] = useState<McpTab>("catalog");
  const [prerequisites, setPrerequisites] = useState<Prerequisites | null>(null);
  const [category, setCategory] = useState<string>("all");
  const [filter, setFilter] = useState("");
  const [trying, setTrying] = useState<string | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [expanded, setExpanded] = useState<Record<string, boolean>>({});
  const [showBuiltInDetails, setShowBuiltInDetails] = useState(false);

  useEffect(() => {
    getResponse("/api/tools/prerequisites")
      .then((res) => (res.ok ? res.json() : null))
      .then(setPrerequisites)
      .catch(() => {});
  }, []);

  const custom = useMcpCustomForm({
    servers,
    tools,
    onSave,
    setProblem,
    setExpanded,
    openCustomTab: () => setTab("custom"),
  });
  const paste = useMcpPaste({ servers, tools, onSave, setProblem });

  function selectTab(next: McpTab) {
    setTab(next);
    setProblem(null);
  }

  return (
    <div className="space-y-5">
      <CommandTools tools={customTools} statuses={customStatus} saving={saving} onSave={onSaveCustom} />

      <McpServerList servers={servers} statuses={statuses} tools={tools} saving={saving} onSave={onSave} edit={custom.edit} expanded={expanded} setExpanded={setExpanded} trying={trying} setTrying={setTrying} />

      <McpAddPanel
        tab={tab}
        onSelect={selectTab}
        problem={problem}
        setProblem={setProblem}
        saving={saving}
        onReload={onReload}
        catalog={{ servers, prerequisites, category, setCategory, filter, setFilter, pick: custom.pick }}
        custom={custom}
        paste={paste}
      />

      <BuiltInTools servers={servers} tools={tools} saving={saving} onSave={onSave} trying={trying} setTrying={setTrying} showBuiltInDetails={showBuiltInDetails} setShowBuiltInDetails={setShowBuiltInDetails} />
    </div>
  );
}
