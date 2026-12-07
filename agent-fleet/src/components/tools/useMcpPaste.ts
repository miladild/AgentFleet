"use client";

import { useState, type Dispatch, type SetStateAction } from "react";
import type { McpServerConfig } from "@/wire/tools";
import { parsePastedServers } from "./mcpImportParse";
import type { ToolConfig } from "@/wire/tools";

type McpPasteInputs = {
  servers: Record<string, McpServerConfig>;
  tools: Record<string, ToolConfig>;
  onSave: (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
  setProblem: Dispatch<SetStateAction<string | null>>;
};

/** The "Paste mcp.json" tab: the pasted text, its preview, and adding the servers it names. */
export function useMcpPaste({ servers, tools, onSave, setProblem }: McpPasteInputs) {
  const [pasted, setPasted] = useState("");
  const pastedPreview = pasted.trim() ? parsePastedServers(pasted) : null;

  async function addPasted() {
    const { servers: found, error } = parsePastedServers(pasted);
    if (error) {
      setProblem(error);
      return;
    }
    const clash = Object.keys(found).filter((name) => servers[name]);
    if (clash.length) {
      setProblem(`Already configured: ${clash.join(", ")}. Remove or rename those first.`);
      return;
    }
    setProblem(null);
    if (await onSave({ ...servers, ...found }, tools)) setPasted("");
  }

  return { pasted, setPasted, pastedPreview, addPasted };
}
