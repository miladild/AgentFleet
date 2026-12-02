import type { Dispatch, SetStateAction } from "react";
import { formPlaceholders, type McpServerForm } from "./toolsForm";

type SetForm = Dispatch<SetStateAction<McpServerForm>>;

/** The name of the server and whether it runs as a command on the hub or is a web address. */
export function McpNameAndRuns({ form, setForm }: { form: McpServerForm; setForm: SetForm }) {
  return (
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
  );
}

/** The command line of a stdio server, or the address of an http one. */
export function McpTargetField({ form, setForm }: { form: McpServerForm; setForm: SetForm }) {
  if (form.type === "http") {
    return (
      <div>
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Address</label>
        <input
          value={form.url}
          onChange={(e) => setForm({ ...form, url: e.target.value })}
          placeholder="https://example.com/mcp"
          className="w-full text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
        />
      </div>
    );
  }
  return (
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
  );
}

/** One input for each value the catalog entry asks for, such as a folder or a token. */
export function McpFillIns({ form, setForm }: { form: McpServerForm; setForm: SetForm }) {
  const placeholders = formPlaceholders(form);
  if (placeholders.length === 0) return null;
  return (
    <div className="space-y-1.5 bg-sky-500/5 border border-sky-500/30 rounded p-2">
      <span className="block text-[11px] text-sky-200">Fill in:</span>
      {placeholders.map((key) => (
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
  );
}
