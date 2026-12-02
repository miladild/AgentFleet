import * as vscode from "vscode";
import { backendJson, fleetToolsUrl } from "./backend";
import { canonicalJson } from "./text";
import { isFleetMcpToolRow, isObject } from "./guards";

interface FleetMcpTool {
  source: string;
  description: string;
  inputSchema: unknown;
}

/**
 * The MCP tools the fleet backend reports, keeping only the entries with the fields a tool needs. Returns an empty list
 * when the backend does not answer or its list is not in the expected shape, so the turn still runs without them.
 */
export async function loadFleetMcpTools(): Promise<FleetMcpTool[]> {
  try {
    const response = await backendJson(fleetToolsUrl());
    if (!response.ok) return [];
    const body: unknown = response.data;
    const tools = isObject(body) ? body.tools : undefined;
    if (!Array.isArray(tools)) return [];
    return tools.filter(isFleetMcpToolRow);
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

/**
 * The names of the VS Code client tools that duplicate a fleet MCP tool, so they can be left out of the request. Compares
 * the full description and normalized input schema, and only suppresses an unambiguous one-to-one match. Similar
 * descriptions alone are not enough to hide a tool from the model.
 */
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
