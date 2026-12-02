import { ToolOutput } from "./ToolTry";
import { TEMPLATES, input, type CommandToolForm as Form } from "./commandToolModel";

/** The form to make a tool from a command, or to change one: its fields, the parameters the model fills in, Try it and Save. */
export function CommandToolForm({
  form,
  setForm,
  testValues,
  setTestValues,
  used,
  busy,
  saving,
  problem,
  test,
  onStartFrom,
  onCancel,
  runTest,
  save,
}: {
  form: Form;
  setForm: (form: Form | null) => void;
  testValues: Record<string, string>;
  setTestValues: (values: Record<string, string>) => void;
  used: string[];
  busy: boolean;
  saving: boolean;
  problem: string | null;
  test: { ok: boolean; output: string; milliseconds: number; ran?: string } | null;
  onStartFrom: (template: (typeof TEMPLATES)[number]) => void;
  onCancel: () => void;
  runTest: () => void;
  save: () => void;
}) {
  return (
    <div className="border border-neutral-700 rounded-md p-3 space-y-3">
      {!form.editing && (
        <div className="flex flex-wrap items-center gap-2">
          <span className="text-[11px] text-neutral-500">Start from:</span>
          {TEMPLATES.map((template) => (
            <button
              key={template.name}
              type="button"
              onClick={() => onStartFrom(template)}
              className="text-[11px] px-2 py-0.5 rounded-full border border-neutral-700 text-neutral-300 hover:bg-neutral-700"
            >
              {template.label}
            </button>
          ))}
        </div>
      )}
      <div className="flex flex-wrap gap-3">
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Name</span>
          <input value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value.toLowerCase() })} placeholder="run_tests" className={`${input} w-44 font-mono`} />
        </label>
        <label className="block flex-1 min-w-60">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">What it does (the model reads this)</span>
          <input value={form.description} onChange={(e) => setForm({ ...form, description: e.target.value })} placeholder="Runs the tests and reports which failed." className={`${input} w-full`} />
        </label>
      </div>
      <label className="block">
        <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Command</span>
        <input value={form.command} onChange={(e) => setForm({ ...form, command: e.target.value })} placeholder="dotnet test {project}" className={`${input} w-full font-mono`} />
        <span className="block text-[11px] text-neutral-600 mt-0.5">
          Put {"{name}"} where the model fills something in. Wrap text with spaces in &quot;double quotes&quot;. For pipes or several
          commands, point it at a script file.
        </span>
      </label>
      <div className="flex flex-wrap gap-3">
        <label className="block flex-1 min-w-60">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Run it in (optional)</span>
          <input value={form.workingDirectory} onChange={(e) => setForm({ ...form, workingDirectory: e.target.value })} placeholder="C:\projects\app  or  {folder}" className={`${input} w-full font-mono`} />
        </label>
        <label className="block">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Time limit (seconds)</span>
          <input value={form.timeoutSeconds} onChange={(e) => setForm({ ...form, timeoutSeconds: e.target.value })} placeholder="120" className={`${input} w-20`} />
        </label>
        <label className="flex items-center gap-1.5 text-xs text-neutral-300 self-end pb-1" title="Only tools that change nothing may run while a plan waits for approval">
          <input type="checkbox" checked={form.readOnly} onChange={(e) => setForm({ ...form, readOnly: e.target.checked })} />
          it only reads (allowed while planning)
        </label>
      </div>

      {used.length > 0 && (
        <div className="space-y-1.5">
          <span className="block text-[10px] uppercase tracking-wide text-neutral-500">What the model fills in</span>
          {used.map((name) => {
            const parameter = form.parameters[name] ?? { description: "", required: true };
            const update = (patch: Partial<typeof parameter>) =>
              setForm({ ...form, parameters: { ...form.parameters, [name]: { ...parameter, ...patch } } });
            return (
              <div key={name} className="flex flex-wrap items-center gap-2">
                <span className="font-mono text-xs text-neutral-200 w-28 truncate">{name}</span>
                <input value={parameter.description} onChange={(e) => update({ description: e.target.value })} placeholder="what to pass, for the model" className={`${input} flex-1 min-w-48`} />
                <label className="flex items-center gap-1 text-[11px] text-neutral-400">
                  <input type="checkbox" checked={parameter.required} onChange={(e) => update({ required: e.target.checked })} />
                  required
                </label>
                <input
                  value={testValues[name] ?? ""}
                  onChange={(e) => setTestValues({ ...testValues, [name]: e.target.value })}
                  placeholder="value to try with"
                  className={`${input} w-44 font-mono`}
                />
              </div>
            );
          })}
        </div>
      )}

      <div className="flex items-center gap-2">
        <button type="button" onClick={runTest} disabled={busy} className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50">
          {busy ? "Running..." : "Try it"}
        </button>
        <button
          type="button"
          onClick={save}
          disabled={saving}
          className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-50"
        >
          {saving ? "Saving..." : form.editing ? "Save changes" : "Add and save"}
        </button>
        <button type="button" onClick={() => onCancel()} className="text-xs text-neutral-500 hover:text-neutral-300">
          Cancel
        </button>
      </div>
      {problem && <p className="text-xs text-red-300">{problem}</p>}
      {test && <ToolOutput result={test} />}
    </div>
  );
}
