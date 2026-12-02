import type { ToolParameter } from "./ToolTry";
import { type McpServerConfig, catalogPlaceholders, fillPlaceholders, joinCommandLine, splitCommandLine } from "./mcpCatalog";

export type ToolConfig = { enabled: boolean; description: string; source: string; parameters?: ToolParameter[] };

export type Prerequisites = { npx: boolean; uvx: boolean; docker: boolean; git: boolean; os: string };

export function missingHint(requires: "npx" | "uvx", os: string): string {
  if (requires === "npx") return "Node.js is not installed on the hub (or not on the backend's PATH): install it from nodejs.org first.";
  return os === "windows"
    ? "uv is not installed on the hub: in PowerShell, winget install astral-sh.uv, then restart the fleet."
    : "uv is not installed on the hub: curl -LsSf https://astral.sh/uv/install.sh | sh, then restart the fleet.";
}
export type McpStatus = { name: string; type: string; enabled: boolean; connected: boolean; toolCount: number; error: string | null };

export type McpTestResult = { ok: boolean; tools: { name: string; description: string; readOnly: boolean }[]; error: string | null };

export type Pair = { key: string; value: string };
export type McpServerForm = {
  editing: string | null;
  name: string;
  type: "stdio" | "http";
  commandLine: string;
  url: string;
  env: Pair[];
  headers: Pair[];
  setup: string | null;
  /** Values for {placeholders} in the command or address, such as the folder a server may use. */
  fills: Record<string, string>;
};

export const EMPTY_FORM: McpServerForm = { editing: null, name: "", type: "stdio", commandLine: "", url: "", env: [], headers: [], setup: null, fills: {} };
export const NAME_PATTERN = /^[a-z0-9][a-z0-9-]{0,31}$/;

const toPairs = (map?: Record<string, string> | null): Pair[] => Object.entries(map ?? {}).map(([key, value]) => ({ key, value }));
const toMap = (pairs: Pair[]): Record<string, string> | null => {
  const entries = pairs.filter((p) => p.key.trim()).map((p) => [p.key.trim(), p.value] as const);
  return entries.length ? Object.fromEntries(entries) : null;
};

export function formToServer(form: McpServerForm): McpServerConfig {
  return form.type === "http"
    ? { type: "http", url: fillPlaceholders(form.url.trim(), form.fills), headers: toMap(form.headers), env: null, enabled: true }
    : { type: "stdio", ...splitCommandLine(fillPlaceholders(form.commandLine.trim(), form.fills)), env: toMap(form.env), enabled: true };
}

export function formPlaceholders(form: McpServerForm): string[] {
  return catalogPlaceholders(form.type === "http" ? form.url : form.commandLine);
}

export function serverToForm(name: string, server: McpServerConfig, setup: string | null = null, editing: string | null = null): McpServerForm {
  return {
    editing,
    name,
    type: server.type === "http" ? "http" : "stdio",
    commandLine: server.type === "http" ? "" : joinCommandLine(server),
    url: server.url ?? "",
    env: toPairs(server.env),
    headers: toPairs(server.headers),
    setup,
    fills: {},
  };
}

/** Saves the MCP servers and the tool switches; the backend applies them. */
export type SaveToolsSettings = (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
