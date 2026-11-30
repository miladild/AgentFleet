"use client";

import { useState } from "react";
import { CommandToolCard } from "./CommandToolCard";
import { CommandToolForm } from "./CommandToolForm";
import { EMPTY, TEMPLATES, placeholders, toForm, toTool, type CommandToolConfig, type CommandToolStatus, type Form } from "./commandToolModel";

export type { CommandToolConfig, CommandToolParameter, CommandToolStatus } from "./commandToolModel";

/**
 * Tools made from a command, in the Tools tab. The command runs as a program with separate arguments, never through a
 * shell, so what the model fills in is always one argument.
 */
export function CommandTools({
  tools,
  statuses,
  saving,
  onSave,
}: {
  tools: Record<string, CommandToolConfig>;
  statuses: CommandToolStatus[];
  saving: boolean;
  onSave: (tools: Record<string, CommandToolConfig>) => Promise<boolean>;
}) {
  const [form, setForm] = useState<Form | null>(null);
  const [trying, setTrying] = useState<string | null>(null);
  const [testValues, setTestValues] = useState<Record<string, string>>({});
  const [test, setTest] = useState<{ ok: boolean; output: string; milliseconds: number; ran?: string } | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const used = form ? [...new Set([...placeholders(form.command), ...placeholders(form.workingDirectory)])] : [];

  function validate(): string | null {
    if (!form) return null;
    const name = form.name.trim();
    if (!/^[a-z][a-z0-9_]{1,47}$/.test(name)) return "Name: 2 to 48 lowercase letters, digits or underscores, starting with a letter, for example run_tests.";
    if (form.editing !== name && tools[name]) return `There is already a tool called ${name}.`;
    if (!form.description.trim()) return "Say what it does: the model decides when to use it from this.";
    if (!form.command.trim()) return "Enter the command, for example dotnet test {project}.";
    if (placeholders(form.command.trim().split(/\s+/)[0] ?? "").length) return "The program itself must be fixed; placeholders only fill in its arguments.";
    return null;
  }

  async function runTest() {
    const error = validate();
    if (error) return setProblem(error);
    setProblem(null);
    setBusy(true);
    setTest(null);
    try {
      const res = await fetch("/api/tools/custom/test", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ name: form!.name.trim(), tool: toTool(form!, true), arguments: testValues }),
      });
      const data = await res.json();
      if (!res.ok) setProblem(data.error ?? `HTTP ${res.status}`);
      else setTest(data);
    } catch {
      setProblem("Could not reach the backend.");
    } finally {
      setBusy(false);
    }
  }

  async function save() {
    const error = validate();
    if (error) return setProblem(error);
    const name = form!.name.trim();
    const next = { ...tools };
    if (form!.editing && form!.editing !== name) delete next[form!.editing];
    next[name] = toTool(form!, form!.editing ? (tools[form!.editing]?.enabled ?? true) : true);
    if (await onSave(next)) {
      setForm(null);
      setTest(null);
      setProblem(null);
    }
  }

  function startEdit(name: string, tool: CommandToolConfig) {
    setForm(toForm(name, tool, name));
    setTest(null);
    setProblem(null);
  }

  function startFrom(template: (typeof TEMPLATES)[number]) {
    setForm(toForm(template.name, template.tool, null));
    setTest(null);
    setProblem(null);
    setTestValues({});
  }

  function closeForm() {
    setForm(null);
    setTest(null);
    setProblem(null);
  }

  return (
    <div className="space-y-2">
      <div className="flex items-baseline justify-between">
        <h3 className="text-xs uppercase tracking-wide text-neutral-500">Your own tools</h3>
        {!form && (
          <button type="button" onClick={() => { setForm({ ...EMPTY }); setTest(null); setProblem(null); }} className="text-[11px] text-sky-400 hover:underline">
            + New tool from a command
          </button>
        )}
      </div>
      <p className="text-xs text-neutral-500">
        Turn a command you run often into a tool: <code>dotnet test {"{project}"}</code> becomes a tool the model calls with a
        project. It runs as a program, not through a shell, so a value the model fills in is always one argument.
      </p>

      {Object.keys(tools).length === 0 && !form && <p className="text-xs text-neutral-600">None yet.</p>}
      {Object.entries(tools).map(([name, tool]) => (
        <CommandToolCard
          key={name}
          name={name}
          tool={tool}
          status={statuses.find((s) => s.name === name)}
          tools={tools}
          saving={saving}
          onSave={onSave}
          trying={trying}
          setTrying={setTrying}
          onEdit={startEdit}
        />
      ))}

      {form && (
        <CommandToolForm
          form={form}
          setForm={setForm}
          testValues={testValues}
          setTestValues={setTestValues}
          used={used}
          busy={busy}
          saving={saving}
          problem={problem}
          test={test}
          onStartFrom={startFrom}
          onCancel={closeForm}
          runTest={runTest}
          save={save}
        />
      )}
    </div>
  );
}
