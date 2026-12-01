import type { Dispatch, SetStateAction } from "react";
import { PairsEditor } from "./PairsEditor";
import { EMPTY_FORM, formPlaceholders, type Form, type TestResult } from "./toolsForm";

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
      <div className="flex flex-wrap gap-3">
        <div>
          <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Name</label>
          <input
            value={form.name}
            onChange={(e) => setForm({ ...form, name: e.target.value.toLowerCase() })}
            placeholder="docs"
            className="w-36 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
          />
        </div>
        <div>
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">How it runs</span>
          <div className="flex gap-3 text-xs text-neutral-300 pt-1">
            <label className="flex items-center gap-1">
              <input type="radio" checked={form.type === "stdio"} onChange={() => setForm({ ...form, type: "stdio" })} />
              a command on the hub
            </label>
            <label className="flex items-center gap-1">
              <input type="radio" checked={form.type === "http"} onChange={() => setForm({ ...form, type: "http" })} />
              a web address
            </label>
          </div>
        </div>
      </div>

      {form.type === "stdio" ? (
        <div>
          <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Command</label>
          <input
            value={form.commandLine}
            onChange={(e) => setForm({ ...form, commandLine: e.target.value })}
            placeholder="npx -y @modelcontextprotocol/server-sequential-thinking"
            className="w-full text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
          />
          <p className="text-[11px] text-neutral-600 mt-0.5">Runs on the hub as the backend&apos;s account. Wrap an argument with spaces in quotes.</p>
        </div>
      ) : (
        <div>
          <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Address</label>
          <input
            value={form.url}
            onChange={(e) => setForm({ ...form, url: e.target.value })}
            placeholder="https://example.com/mcp"
            className="w-full text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
          />
        </div>
      )}

      {formPlaceholders(form).length > 0 && (
        <div className="space-y-1.5 bg-sky-500/5 border border-sky-500/30 rounded p-2">
          <span className="block text-[11px] text-sky-200">Fill in:</span>
          {formPlaceholders(form).map((key) => (
            <label key={key} className="flex items-center gap-2">
              <span className="w-28 text-xs font-mono text-neutral-300">{key}</span>
              <input
                value={form.fills[key] ?? ""}
                onChange={(e) => setForm({ ...form, fills: { ...form.fills, [key]: e.target.value } })}
                placeholder={key === "folder" || key === "repository" ? "C:\\projects\\my-app" : ""}
                className="flex-1 text-xs px-2 py-1 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
              />
            </label>
          ))}
        </div>
      )}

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

      {test && (
        test.ok ? (
          <div className="text-xs bg-emerald-500/10 border border-emerald-500/30 rounded p-2">
            <p className="text-emerald-300">Works: it started and offers {test.tools.length} tools.</p>
            <ul className="mt-1 space-y-0.5 max-h-40 overflow-y-auto">
              {test.tools.map((t) => (
                <li key={t.name} className="text-neutral-400">
                  <span className="font-mono text-neutral-200">{t.name}</span>
                  {t.readOnly && <span className="text-[10px] text-sky-300"> read-only</span>} {t.description.slice(0, 120)}
                </li>
              ))}
            </ul>
          </div>
        ) : (
          <div className="text-xs bg-red-500/10 border border-red-500/30 rounded p-2">
            <p className="text-red-300">It did not start.</p>
            <pre className="mt-1 whitespace-pre-wrap break-words text-red-200 max-h-40 overflow-y-auto">{test.error}</pre>
          </div>
        )
      )}
    </div>
  );
}
