type CommandToolParameter = { name: string; description?: string | null; required: boolean };

export type CommandToolConfig = {
  description: string;
  command: string;
  parameters?: CommandToolParameter[] | null;
  workingDirectory?: string | null;
  timeoutSeconds?: number | null;
  readOnly: boolean;
  enabled: boolean;
};

export type CommandToolStatus = { name: string; enabled: boolean; offered: boolean; problem: string | null };

export type CommandToolForm = {
  editing: string | null;
  name: string;
  description: string;
  command: string;
  workingDirectory: string;
  timeoutSeconds: string;
  readOnly: boolean;
  parameters: Record<string, { description: string; required: boolean }>;
};

export const EMPTY: CommandToolForm = { editing: null, name: "", description: "", command: "", workingDirectory: "", timeoutSeconds: "", readOnly: false, parameters: {} };

// Starting points for the commands people most often want as a tool.
export const TEMPLATES: { label: string; name: string; tool: CommandToolConfig }[] = [
  {
    label: ".NET tests",
    name: "run_dotnet_tests",
    tool: {
      description: "Runs the .NET tests of a project or solution and reports which failed. Use it after changing C# code.",
      command: "dotnet test {project} --nologo",
      parameters: [{ name: "project", description: "Path to the test project, the solution, or its folder", required: true }],
      readOnly: false,
      enabled: true,
    },
  },
  {
    label: "npm script",
    name: "run_npm_script",
    tool: {
      description: "Runs an npm script from package.json, such as test, build or lint, in a JavaScript or TypeScript project.",
      command: "npm run {script}",
      workingDirectory: "{folder}",
      parameters: [
        { name: "script", description: "The script's name in package.json, for example test", required: true },
        { name: "folder", description: "The project folder, where package.json is", required: true },
      ],
      readOnly: false,
      enabled: true,
    },
  },
  {
    label: "pytest",
    name: "run_pytest",
    tool: {
      description: "Runs Python tests with pytest and reports which failed.",
      command: "python -m pytest {path} -q",
      parameters: [{ name: "path", description: "A test file or folder", required: true }],
      readOnly: false,
      enabled: true,
    },
  },
  {
    label: "Format C#",
    name: "format_dotnet",
    tool: {
      description: "Formats C# code with dotnet format, following the project's .editorconfig.",
      command: "dotnet format {project}",
      parameters: [{ name: "project", description: "Path to the project or solution", required: true }],
      readOnly: false,
      enabled: true,
    },
  },
];

export const placeholders = (text: string) => [...new Set([...text.matchAll(/\{([A-Za-z_][A-Za-z0-9_]{0,40})\}/g)].map((m) => m[1]))];

export function toForm(name: string, tool: CommandToolConfig, editing: string | null): CommandToolForm {
  return {
    editing,
    name,
    description: tool.description,
    command: tool.command,
    workingDirectory: tool.workingDirectory ?? "",
    timeoutSeconds: tool.timeoutSeconds ? String(tool.timeoutSeconds) : "",
    readOnly: tool.readOnly,
    parameters: Object.fromEntries((tool.parameters ?? []).map((p) => [p.name, { description: p.description ?? "", required: p.required }])),
  };
}

export function toTool(form: CommandToolForm, enabled: boolean): CommandToolConfig {
  const used = [...new Set([...placeholders(form.command), ...placeholders(form.workingDirectory)])];
  return {
    description: form.description.trim(),
    command: form.command.trim(),
    workingDirectory: form.workingDirectory.trim() || null,
    timeoutSeconds: Number(form.timeoutSeconds) || null,
    readOnly: form.readOnly,
    enabled,
    parameters: used.map((name) => ({
      name,
      description: form.parameters[name]?.description.trim() || null,
      required: form.parameters[name]?.required ?? true,
    })),
  };
}

export const input = "text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200";
