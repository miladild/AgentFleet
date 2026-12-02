import type { McpServerConfig } from "./mcpCatalog";
import { isRecord } from "../shared/guards.ts";

/**
 * Reads what people paste: a whole VS Code mcp.json ({"servers": {...}}), a file in the style desktop apps use
 * ({"mcpServers": {...}}), or just the servers object ({"name": {...}}).
 */
export function parsePastedServers(text: string): { servers: Record<string, McpServerConfig>; error: string | null } {
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch (error) {
    return { servers: {}, error: `That is not valid JSON: ${(error as Error).message}` };
  }
  if (!isRecord(parsed)) {
    return { servers: {}, error: "Expected a JSON object." };
  }
  const root = parsed;
  const map = (root.servers ?? root.mcpServers ?? root) as Record<string, unknown>;
  const servers: Record<string, McpServerConfig> = {};
  for (const [rawName, value] of Object.entries(map)) {
    if (!value || typeof value !== "object") continue;
    const entry = value as Record<string, unknown>;
    const name = rawName.toLowerCase().replace(/[^a-z0-9-]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 32);
    if (!name) continue;
    const url = typeof entry.url === "string" ? entry.url : null;
    const type = typeof entry.type === "string" && entry.type !== "sse" && entry.type !== "streamableHttp"
      ? (entry.type === "http" ? "http" : "stdio")
      : url
        ? "http"
        : "stdio";
    servers[name] = {
      type,
      command: typeof entry.command === "string" ? entry.command : null,
      args: Array.isArray(entry.args) ? entry.args.filter((a): a is string => typeof a === "string") : null,
      env: isStringMap(entry.env) ? entry.env : null,
      url,
      headers: isStringMap(entry.headers) ? entry.headers : null,
      enabled: entry.disabled === true ? false : true,
    };
  }
  if (Object.keys(servers).length === 0) {
    return { servers, error: "No servers found. Paste an object with a \"servers\" or \"mcpServers\" section." };
  }
  return { servers, error: null };
}

/** An object whose every value is text, such as an env or headers block; anything else is dropped. */
function isStringMap(value: unknown): value is Record<string, string> {
  return isRecord(value) && Object.values(value).every((v) => typeof v === "string");
}
