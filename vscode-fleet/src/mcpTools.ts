import * as vscode from "vscode";
import { backendFetch, fleetToolsUrl } from "./backend";
import { canonicalJson } from "./text";

interface FleetMcpTool {
  source: string;
  description: string;
  inputSchema: unknown;
}

export async function loadFleetMcpTools(): Promise<FleetMcpTool[]> {
  try {
    const response = await backendFetch(fleetToolsUrl());
    if (!response.ok) return [];
    const body = (await response.json()) as { tools?: unknown };
    if (!Array.isArray(body.tools)) return [];
    return body.tools.filter(
      (tool): tool is FleetMcpTool =>
        !!tool &&
        typeof tool === "object" &&
        typeof (tool as FleetMcpTool).source === "string" &&
        typeof (tool as FleetMcpTool).description === "string" &&
        !!(tool as FleetMcpTool).inputSchema &&
        typeof (tool as FleetMcpTool).inputSchema === "object",
    );
  } catch {
    return [];
  }
}

function toolFingerprint(description: string, inputSchema: unknown): string | null {
  if (!inputSchema || typeof inputSchema !== "object") return null;
  const normalizedDescription = description.trim().replace(/\s+/g, " ").toLocaleLowerCase();
  if (!normalizedDescription) return null;
  return `${normalizedDescription}\u0000${canonicalJson(inputSchema)}`;
}

// Compare the full description and normalized input schema, and only suppress an
// unambiguous one-to-one match. Similar descriptions alone are not enough to hide
// a tool from the model.
export function duplicateFleetMcpToolNames(
  clientTools: readonly vscode.LanguageModelToolInformation[],
  fleetTools: readonly FleetMcpTool[],
): Set<string> {
  const fleetCounts = new Map<string, number>();
  for (const tool of fleetTools) {
    const fingerprint = toolFingerprint(tool.description, tool.inputSchema);
    if (fingerprint) fleetCounts.set(fingerprint, (fleetCounts.get(fingerprint) ?? 0) + 1);
  }

  const clientCounts = new Map<string, number>();
  const clientFingerprints = new Map<string, string>();
  for (const tool of clientTools) {
    const fingerprint = toolFingerprint(tool.description, tool.inputSchema);
    if (!fingerprint) continue;
    clientFingerprints.set(tool.name, fingerprint);
    clientCounts.set(fingerprint, (clientCounts.get(fingerprint) ?? 0) + 1);
  }

  return new Set(
    [...clientFingerprints]
      .filter(([_, fingerprint]) => fleetCounts.get(fingerprint) === 1 && clientCounts.get(fingerprint) === 1)
      .map(([name]) => name),
  );
}
