import type { ToolParameter } from "./ToolTry";
import { type McpServerConfig, catalogPlaceholders, fillPlaceholders, joinCommandLine, splitCommandLine } from "./mcpCatalog";

/** One tool's switch, description and parameters as the tools settings form holds them. */
export type ToolConfig = { enabled: boolean; description: string; source: string; parameters?: ToolParameter[] };

/** Which launchers the hub found, and the operating system it runs on, so the form can say what is missing. */
export type Prerequisites = { npx: boolean; uvx: boolean; docker: boolean; git: boolean; os: string };

/** The install hint shown when a catalog server needs npx or uvx and the hub lacks it; the uv command differs by operating system. */
export function missingHint(requires: "npx" | "uvx", os: string): string {
  if (requires === "npx") return "Node.js is not installed on the hub (or not on the backend's PATH): install it from nodejs.org first.";
  return os === "windows"
    ? "uv is not installed on the hub: in PowerShell, winget install astral-sh.uv, then restart the fleet."
    : "uv is not installed on the hub: curl -LsSf https://astral.sh/uv/install.sh | sh, then restart the fleet.";
}
/** One MCP server's live state as the status endpoint reports it: enabled, connected, tool count and last error. */
export type McpStatus = { name: string; type: string; enabled: boolean; connected: boolean; toolCount: number; error: string | null };

/** The outcome of testing an MCP server before it is saved: whether it answered, the tools it lists and any error. */
export type McpTestResult = { ok: boolean; tools: { name: string; description: string; readOnly: boolean }[]; error: string | null };

/** One key and value row of the environment or header editor; rows with an empty key are dropped on save. */
export type Pair = { key: string; value: string };
/** The working state of the MCP server form. editing holds the original name when an existing server is changed, and null for a new one. */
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

/** The starting values of a new MCP server form: no rows, no setup text and no placeholder fills. */
export const EMPTY_FORM: McpServerForm = { editing: null, name: "", type: "stdio", commandLine: "", url: "", env: [], headers: [], setup: null, fills: {} };
/** The allowed server name: 1 to 32 lowercase letters, digits or hyphens, starting with a letter or digit. */
export const NAME_PATTERN = /^[a-z0-9][a-z0-9-]{0,31}$/;

const toPairs = (map?: Record<string, string> | null): Pair[] => Object.entries(map ?? {}).map(([key, value]) => ({ key, value }));
const toMap = (pairs: Pair[]): Record<string, string> | null => {
  const entries = pairs.filter((p) => p.key.trim()).map((p) => [p.key.trim(), p.value] as const);
  return entries.length ? Object.fromEntries(entries) : null;
};

/** Builds the server config to store from the form, filling placeholders and splitting the command line into program and arguments. */
export function formToServer(form: McpServerForm): McpServerConfig {
  return form.type === "http"
    ? { type: "http", url: fillPlaceholders(form.url.trim(), form.fills), headers: toMap(form.headers), env: null, enabled: true }
    : { type: "stdio", ...splitCommandLine(fillPlaceholders(form.commandLine.trim(), form.fills)), env: toMap(form.env), enabled: true };
}

/** Lists the {placeholder} names still used in the command or address, so the form can ask for their values. */
export function formPlaceholders(form: McpServerForm): string[] {
  return catalogPlaceholders(form.type === "http" ? form.url : form.commandLine);
}

/** Fills the form from a saved server config, for editing it or for starting from a catalog entry. */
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
