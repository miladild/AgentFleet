import type { CommandToolConfig } from "@/wire/tools";
import { placeholders, type CommandToolForm } from "./commandToolModel";

/** The first problem with a command tool's form, or null when it can be tested and saved. */
export function validateCommandTool(form: CommandToolForm, tools: Record<string, CommandToolConfig>): string | null {
  const name = form.name.trim();
  if (!/^[a-z][a-z0-9_]{1,47}$/.test(name)) return "Name: 2 to 48 lowercase letters, digits or underscores, starting with a letter, for example run_tests.";
  if (form.editing !== name && tools[name]) return `There is already a tool called ${name}.`;
  if (!form.description.trim()) return "Say what it does: the model decides when to use it from this.";
  if (!form.command.trim()) return "Enter the command, for example dotnet test {project}.";
  if (placeholders(form.command.trim().split(/\s+/)[0] ?? "").length) return "The program itself must be fixed; placeholders only fill in its arguments.";
  return null;
}
