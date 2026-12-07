/** One tool's switch, description and parameters as the tools settings form holds them. */
export type ToolConfig = { enabled: boolean; description: string; source: string; parameters?: ToolParameter[] };

/** Which launchers the hub found, and the operating system it runs on, so the form can say what is missing. */
export type Prerequisites = { npx: boolean; uvx: boolean; docker: boolean; git: boolean; os: string };

/** One MCP server's live state as the status endpoint reports it: enabled, connected, tool count and last error. */
export type McpStatus = { name: string; type: string; enabled: boolean; connected: boolean; toolCount: number; error: string | null };

/** The outcome of testing an MCP server before it is saved: whether it answered, the tools it lists and any error. */
export type McpTestResult = { ok: boolean; tools: { name: string; description: string; readOnly: boolean }[]; error: string | null };

/** One MCP server as the hub stores it: a transport type (stdio or http), its command or URL, optional environment and headers, and whether it is switched on. */
export type McpServerConfig = {
  type: string;
  command?: string | null;
  args?: string[] | null;
  env?: Record<string, string> | null;
  url?: string | null;
  headers?: Record<string, string> | null;
  enabled: boolean;
};

export type CommandToolParameter = { name: string; description?: string | null; required: boolean };

/** The saved shape of one command tool. The command may hold {name} placeholders, and each one becomes a parameter of the tool. */
export type CommandToolConfig = {
  description: string;
  command: string;
  parameters?: CommandToolParameter[] | null;
  workingDirectory?: string | null;
  timeoutSeconds?: number | null;
  readOnly: boolean;
  enabled: boolean;
};

/** Whether a command tool is enabled and offered to the model, and the problem that stops it when it is not. */
export type CommandToolStatus = { name: string; enabled: boolean; offered: boolean; problem: string | null };

/** One parameter of a tool as the try-it form needs it: its name, JSON type, description and whether it is required. */
export type ToolParameter = { name: string; type: string; description: string | null; required: boolean };
