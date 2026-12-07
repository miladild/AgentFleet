"use client";

import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import { useState, type Dispatch, type SetStateAction } from "react";
import { sendJson } from "../shared/apiClient";
import type { McpServerConfig } from "@/wire/tools";
import type { CatalogEntry } from "./mcpCatalog";
import { validateMcpForm } from "./mcpFormModel";
import type { McpTestResult, ToolConfig } from "@/wire/tools";
import { EMPTY_FORM, formToServer, serverToForm, type McpServerForm } from "./toolsForm";

type McpCustomFormInputs = {
  servers: Record<string, McpServerConfig>;
  tools: Record<string, ToolConfig>;
  onSave: (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
  setProblem: Dispatch<SetStateAction<string | null>>;
  setExpanded: Dispatch<SetStateAction<Record<string, boolean>>>;
  openCustomTab: () => void;
};

/** The custom server form: filling it from a catalog entry or an existing server, testing it, and saving it. */
export function useMcpCustomForm({ servers, tools, onSave, setProblem, setExpanded, openCustomTab }: McpCustomFormInputs) {
  const [form, setForm] = useState<McpServerForm>(EMPTY_FORM);
  const [test, setTest] = useState<McpTestResult | null>(null);
  const [testing, setTesting] = useState(false);

  function pick(entry: CatalogEntry) {
    let name = entry.id;
    for (let n = 2; servers[name]; n++) name = `${entry.id}-${n}`;
    setForm(serverToForm(name, entry.server, entry.setup ?? null));
    setTest(null);
    setProblem(null);
    openCustomTab();
  }

  function edit(name: string) {
    setForm(serverToForm(name, servers[name], null, name));
    setTest(null);
    setProblem(null);
    openCustomTab();
  }

  async function runTest() {
    const error = validateMcpForm(form, servers);
    if (error) {
      setProblem(error);
      return;
    }
    setProblem(null);
    setTesting(true);
    setTest(null);
    try {
      const res = await sendJson("/api/mcp/test", "POST", { name: form.name.trim(), server: formToServer(form) });
      const data = await res.json();
      setTest(res.ok ? data : { ok: false, tools: [], error: data.error ?? `HTTP ${res.status}` });
    } catch {
      setTest({ ok: false, tools: [], error: BACKEND_UNREACHABLE });
    } finally {
      setTesting(false);
    }
  }

  async function addFromForm() {
    const error = validateMcpForm(form, servers);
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

  return { form, setForm, test, setTest, testing, pick, edit, runTest, addFromForm };
}
