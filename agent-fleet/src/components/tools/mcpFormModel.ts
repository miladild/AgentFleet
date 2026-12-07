import type { McpServerConfig } from "@/wire/tools";
import { NAME_PATTERN, formPlaceholders, type McpServerForm } from "./toolsForm";

/** The first problem with the custom server form, or null when it can be tested and saved. */
export function validateMcpForm(form: McpServerForm, servers: Record<string, McpServerConfig>): string | null {
  const name = form.name.trim();
  if (!NAME_PATTERN.test(name)) return "Name: 1 to 32 lowercase letters, digits or hyphens, for example docs or github.";
  if (form.editing !== name && servers[name]) return `There is already a server called ${name}.`;
  if (form.type === "http" && !/^https?:\/\//.test(form.url.trim())) return "Enter the server's address, starting with http:// or https://.";
  if (form.type === "stdio" && !form.commandLine.trim()) return "Enter the command that starts the server, for example npx -y @scope/server.";
  const unfilled = formPlaceholders(form).filter((key) => !form.fills[key]?.trim());
  if (unfilled.length) return `Fill in ${unfilled.join(", ")} first.`;
  return null;
}
