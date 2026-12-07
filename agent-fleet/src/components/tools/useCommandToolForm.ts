"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState } from "react";
import { sendJson } from "../shared/apiClient";
import type { CommandToolConfig } from "@/wire/tools";
import { EMPTY, TEMPLATES, placeholders, toForm, toTool, type CommandToolForm } from "./commandToolModel";
import { validateCommandTool } from "./commandToolFormModel";

/** The outcome of running a command tool test: whether it succeeded, its output, how long it took and the command that ran. */
type CommandTestResult = { ok: boolean; output: string; milliseconds: number; ran?: string };

/** The form for a command tool: starting from a template or an existing tool, testing it, and saving it. */
export function useCommandToolForm(tools: Record<string, CommandToolConfig>, onSave: (tools: Record<string, CommandToolConfig>) => Promise<boolean>) {
  const [form, setForm] = useState<CommandToolForm | null>(null);
  const [testValues, setTestValues] = useState<Record<string, string>>({});
  const [test, setTest] = useState<CommandTestResult | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const used = form ? [...new Set([...placeholders(form.command), ...placeholders(form.workingDirectory)])] : [];

  async function runTest() {
    const error = validateCommandTool(form!, tools);
    if (error) return setProblem(error);
    setProblem(null);
    setBusy(true);
    setTest(null);
    try {
      const res = await sendJson("/api/tools/custom/test", "POST", { name: form!.name.trim(), tool: toTool(form!, true), arguments: testValues });
      const data = await res.json();
      if (!res.ok) setProblem(data.error ?? `HTTP ${res.status}`);
      else setTest(data);
    } catch {
      setProblem(BACKEND_UNREACHABLE);
    } finally {
      setBusy(false);
    }
  }

  async function save() {
    const error = validateCommandTool(form!, tools);
    if (error) return setProblem(error);
    const name = form!.name.trim();
    const next = { ...tools };
    if (form!.editing && form!.editing !== name) delete next[form!.editing];
    next[name] = toTool(form!, form!.editing ? (tools[form!.editing]?.enabled ?? true) : true);
    if (await onSave(next)) closeForm();
  }

  function closeForm() {
    setForm(null);
    setTest(null);
    setProblem(null);
  }

  function startNew() {
    setForm({ ...EMPTY });
    setTest(null);
    setProblem(null);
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

  return { form, setForm, testValues, setTestValues, test, problem, busy, used, runTest, save, closeForm, startNew, startEdit, startFrom };
}
