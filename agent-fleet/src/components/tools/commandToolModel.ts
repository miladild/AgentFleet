type CommandToolParameter = { name: string; description?: string | null; required: boolean };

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

/** The form state while one command tool is edited. editing holds the tool's name as saved, or null for a new tool. */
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

/** A blank command-tool form, the starting state when a new tool is added. */
export const EMPTY: CommandToolForm = { editing: null, name: "", description: "", command: "", workingDirectory: "", timeoutSeconds: "", readOnly: false, parameters: {} };

/** Ready-made command tools (tests, npm scripts, pytest, C# formatting) that the add form offers as starting points. */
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

/** The distinct {name} placeholders in a text, in the order they first appear, so the form can ask for a value for each. */
export const placeholders = (text: string) => [...new Set([...text.matchAll(/\{([A-Za-z_][A-Za-z0-9_]{0,40})\}/g)].map((m) => m[1]))];

/** Turns a saved command tool into form state so the editor can show and change it. */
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

/** Turns the form back into the saved shape: trims the text and makes each placeholder used in the command or working folder a parameter. */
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

/** The shared CSS class string for the command-tool form's text inputs, so they all look the same. */
export const input = "text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200";
