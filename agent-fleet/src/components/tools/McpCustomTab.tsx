import type { Dispatch, SetStateAction } from "react";
import { PairsEditor } from "./PairsEditor";
import { McpFillIns, McpNameAndRuns, McpTargetField } from "./McpFormFields";
import { McpTestResult } from "./McpTestResult";
import type { McpTestResult as TestResult } from "@/wire/tools";
import { EMPTY_FORM, type McpServerForm as Form } from "./toolsForm";

/** The custom tab of the MCP add panel: a form for the server's name, command or URL, fill-ins, environment variables or headers, with a test before saving. */
export function McpCustomTab({
  form,
  setForm,
  saving,
  testing,
  test,
  setTest,
  setProblem,
  runTest,
  addFromForm,
}: {
  form: Form;
  setForm: Dispatch<SetStateAction<Form>>;
  saving: boolean;
  testing: boolean;
  test: TestResult | null;
  setTest: Dispatch<SetStateAction<TestResult | null>>;
  setProblem: Dispatch<SetStateAction<string | null>>;
  runTest: () => Promise<void>;
  addFromForm: () => Promise<void>;
}) {
  return (
    <div className="space-y-3">
      {form.setup && <p className="text-xs text-amber-200 bg-amber-500/10 border border-amber-500/30 rounded p-2">{form.setup}</p>}
      <McpNameAndRuns form={form} setForm={setForm} />

      <McpTargetField form={form} setForm={setForm} />

      <McpFillIns form={form} setForm={setForm} />

      {form.type === "stdio" ? (
        <PairsEditor
          label="Environment variables"
          hint="None. Add one if the server needs a key, for example API_KEY = ${env:MY_API_KEY}."
          pairs={form.env}
          onChange={(env) => setForm({ ...form, env })}
        />
      ) : (
        <PairsEditor
          label="Headers"
          hint="None. Add one if the server needs a token, for example Authorization = Bearer ${env:MY_TOKEN}."
          pairs={form.headers}
          onChange={(headers) => setForm({ ...form, headers })}
        />
      )}
      <p className="text-[11px] text-neutral-600">
        <code>{"${env:NAME}"}</code> is replaced with that environment variable on the hub, so secrets stay out of the config file.
      </p>

      <div className="flex items-center gap-2">
        <button type="button" onClick={runTest} disabled={testing} className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50">
          {testing ? "Starting it..." : "Test"}
        </button>
        <button
          type="button"
          onClick={addFromForm}
          disabled={saving}
          className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-50"
        >
          {saving ? "Saving..." : form.editing ? "Save changes" : "Add and save"}
        </button>
        {(form.editing || form.name) && (
          <button type="button" onClick={() => { setForm(EMPTY_FORM); setTest(null); setProblem(null); }} className="text-xs text-neutral-500 hover:text-neutral-300">
            Clear
          </button>
        )}
      </div>

      {test && <McpTestResult test={test} />}
    </div>
  );
}
