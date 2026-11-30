"use client";

import { useEffect, useState } from "react";
import { CommandTools, type CommandToolConfig, type CommandToolStatus } from "./CommandTools";
import { McpImportPanel } from "./McpImportPanel";
import { type CatalogEntry, type McpServerConfig, parsePastedServers } from "./mcpCatalog";
import { BuiltInTools } from "./tools/BuiltInTools";
import { McpCatalogTab } from "./tools/McpCatalogTab";
import { McpCustomTab } from "./tools/McpCustomTab";
import { McpPasteTab } from "./tools/McpPasteTab";
import { McpServerList } from "./tools/McpServerList";
import { EMPTY_FORM, NAME_PATTERN, formPlaceholders, formToServer, serverToForm, type Form, type McpStatus, type Prerequisites, type TestResult, type ToolConfig } from "./tools/toolsForm";

export type { McpStatus, ToolConfig } from "./tools/toolsForm";

type Props = {
  servers: Record<string, McpServerConfig>;
  statuses: McpStatus[];
  tools: Record<string, ToolConfig>;
  customTools: Record<string, CommandToolConfig>;
  customStatus: CommandToolStatus[];
  saving: boolean;
  /** Save with these servers and tool switches; tools and MCP servers apply immediately on the backend. */
  onSave: (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
  onSaveCustom: (customTools: Record<string, CommandToolConfig>) => Promise<boolean>;
  /** The backend changed the config itself (an import): load it again. */
  onReload: () => void;
};

/** The Tools part of the Config panel: MCP servers (catalog, custom, paste), their tools, and the built-in tools. */
export function ToolsSettings({ servers, statuses, tools, customTools, customStatus, saving, onSave, onSaveCustom, onReload }: Props) {
  const [tab, setTab] = useState<"catalog" | "custom" | "paste" | "import">("catalog");
  const [prerequisites, setPrerequisites] = useState<Prerequisites | null>(null);
  const [category, setCategory] = useState<string>("all");
  const [filter, setFilter] = useState("");
  const [trying, setTrying] = useState<string | null>(null);

  useEffect(() => {
    fetch("/api/tools/prerequisites")
      .then((res) => (res.ok ? res.json() : null))
      .then(setPrerequisites)
      .catch(() => {});
  }, []);
  const [form, setForm] = useState<Form>(EMPTY_FORM);
  const [test, setTest] = useState<TestResult | null>(null);
  const [testing, setTesting] = useState(false);
  const [problem, setProblem] = useState<string | null>(null);
  const [pasted, setPasted] = useState("");
  const [expanded, setExpanded] = useState<Record<string, boolean>>({});
  const [showBuiltInDetails, setShowBuiltInDetails] = useState(false);


  function pick(entry: CatalogEntry) {
    let name = entry.id;
    for (let n = 2; servers[name]; n++) name = `${entry.id}-${n}`;
    setForm(serverToForm(name, entry.server, entry.setup ?? null));
    setTest(null);
    setProblem(null);
    setTab("custom");
  }

  function edit(name: string) {
    setForm(serverToForm(name, servers[name], null, name));
    setTest(null);
    setProblem(null);
    setTab("custom");
  }

  function validate(): string | null {
    const name = form.name.trim();
    if (!NAME_PATTERN.test(name)) return "Name: 1 to 32 lowercase letters, digits or hyphens, for example docs or github.";
    if (form.editing !== name && servers[name]) return `There is already a server called ${name}.`;
    if (form.type === "http" && !/^https?:\/\//.test(form.url.trim())) return "Enter the server's address, starting with http:// or https://.";
    if (form.type === "stdio" && !form.commandLine.trim()) return "Enter the command that starts the server, for example npx -y @scope/server.";
    const unfilled = formPlaceholders(form).filter((key) => !form.fills[key]?.trim());
    if (unfilled.length) return `Fill in ${unfilled.join(", ")} first.`;
    return null;
  }

  async function runTest() {
    const error = validate();
    if (error) {
      setProblem(error);
      return;
    }
    setProblem(null);
    setTesting(true);
    setTest(null);
    try {
      const res = await fetch("/api/mcp/test", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ name: form.name.trim(), server: formToServer(form) }),
      });
      const data = await res.json();
      setTest(res.ok ? data : { ok: false, tools: [], error: data.error ?? `HTTP ${res.status}` });
    } catch {
      setTest({ ok: false, tools: [], error: "Could not reach the backend." });
    } finally {
      setTesting(false);
    }
  }

  async function addFromForm() {
    const error = validate();
    if (error) {
      setProblem(error);
      return;
    }
    const name = form.name.trim();
    const next = { ...servers };
    if (form.editing && form.editing !== name) delete next[form.editing];
    next[name] = { ...formToServer(form), enabled: form.editing ? (servers[form.editing]?.enabled ?? true) : true };
    if (await onSave(next, tools)) {
      setForm(EMPTY_FORM);
      setTest(null);
      setExpanded((e) => ({ ...e, [name]: true }));
    }
  }

  async function addPasted() {
    const { servers: found, error } = parsePastedServers(pasted);
    if (error) {
      setProblem(error);
      return;
    }
    const clash = Object.keys(found).filter((name) => servers[name]);
    if (clash.length) {
      setProblem(`Already configured: ${clash.join(", ")}. Remove or rename those first.`);
      return;
    }
    setProblem(null);
    if (await onSave({ ...servers, ...found }, tools)) setPasted("");
  }

  const pastedPreview = pasted.trim() ? parsePastedServers(pasted) : null;

  return (
    <div className="space-y-5">
      <CommandTools tools={customTools} statuses={customStatus} saving={saving} onSave={onSaveCustom} />


      <McpServerList servers={servers} statuses={statuses} tools={tools} saving={saving} onSave={onSave} edit={edit} expanded={expanded} setExpanded={setExpanded} trying={trying} setTrying={setTrying} />

      <div className="border border-neutral-700 rounded-md">
        <div className="flex border-b border-neutral-700 text-xs">
          {([
            ["catalog", "Pick from a list"],
            ["import", "From your other apps"],
            ["custom", form.editing ? `Edit ${form.editing}` : "Custom server"],
            ["paste", "Paste mcp.json"],
          ] as const).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => {
                setTab(key);
                setProblem(null);
              }}
              className={`px-3 py-2 ${tab === key ? "text-neutral-100 border-b-2 border-sky-400" : "text-neutral-500 hover:text-neutral-300"}`}
            >
              {label}
            </button>
          ))}
        </div>

        <div className="p-3 space-y-3">
          {tab === "catalog" && (
            <McpCatalogTab servers={servers} prerequisites={prerequisites} category={category} setCategory={setCategory} filter={filter} setFilter={setFilter} pick={pick} />
          )}
          {tab === "import" && <McpImportPanel onImported={onReload} />}
          {tab === "custom" && (
            <McpCustomTab form={form} setForm={setForm} saving={saving} testing={testing} test={test} setTest={setTest} setProblem={setProblem} runTest={runTest} addFromForm={addFromForm} />
          )}
          {tab === "paste" && (
            <McpPasteTab pasted={pasted} setPasted={setPasted} pastedPreview={pastedPreview} addPasted={addPasted} saving={saving} />
          )}
          {problem && <p className="text-xs text-red-300">{problem}</p>}
        </div>
      </div>

      <BuiltInTools servers={servers} tools={tools} saving={saving} onSave={onSave} trying={trying} setTrying={setTrying} showBuiltInDetails={showBuiltInDetails} setShowBuiltInDetails={setShowBuiltInDetails} />
    </div>
  );
}
