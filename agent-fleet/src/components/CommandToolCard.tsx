import { ToolTry } from "./ToolTry";
import type { CommandToolConfig, CommandToolStatus } from "./commandToolModel";

/** One of the user's tools in the list: its state, Try, Turn on or off, Edit and Remove, and the Try panel when open. */
export function CommandToolCard({
  name,
  tool,
  status,
  tools,
  saving,
  onSave,
  trying,
  setTrying,
  onEdit,
}: {
  name: string;
  tool: CommandToolConfig;
  status: CommandToolStatus | undefined;
  tools: Record<string, CommandToolConfig>;
  saving: boolean;
  onSave: (tools: Record<string, CommandToolConfig>) => Promise<boolean>;
  trying: string | null;
  setTrying: (name: string | null) => void;
  onEdit: (name: string, tool: CommandToolConfig) => void;
}) {
  return (
    <div className="bg-neutral-800/60 border border-neutral-700 rounded-md p-3">
      <div className="flex items-center gap-3">
        <span className="font-mono text-sm text-neutral-100">{name}</span>
        {tool.readOnly && <span className="text-[10px] text-sky-300">read-only</span>}
        <span className={`text-[11px] ${!tool.enabled ? "text-neutral-500" : status?.problem ? "text-red-400" : "text-emerald-400"}`}>
          {!tool.enabled ? "off" : status?.problem ? "not offered" : "on"}
        </span>
        <div className="ml-auto flex items-center gap-3 text-xs">
          {tool.enabled && !status?.problem && (
            <button type="button" onClick={() => setTrying(trying === name ? null : name)} className="text-sky-400 hover:underline">
              Try
            </button>
          )}
          <button type="button" disabled={saving} onClick={() => onSave({ ...tools, [name]: { ...tool, enabled: !tool.enabled } })} className="text-neutral-300 hover:text-white disabled:opacity-40">
            {tool.enabled ? "Turn off" : "Turn on"}
          </button>
          <button type="button" onClick={() => onEdit(name, tool)} className="text-neutral-300 hover:text-white">
            Edit
          </button>
          <button
            type="button"
            disabled={saving}
            onClick={() => {
              const { [name]: _removed, ...rest } = tools;
              void onSave(rest);
            }}
            className="text-red-400 hover:text-red-300 disabled:opacity-40"
          >
            Remove
          </button>
        </div>
      </div>
      <p className="text-xs text-neutral-400 mt-1">{tool.description}</p>
      <p className="text-[11px] font-mono text-neutral-500 break-all">
        {tool.command}
        {tool.workingDirectory ? `   (in ${tool.workingDirectory})` : ""}
      </p>
      {status?.problem && <p className="text-[11px] text-red-300">{status.problem}</p>}
      {trying === name && (
        <ToolTry
          name={name}
          parameters={(tool.parameters ?? []).map((p) => ({ name: p.name, type: "string", description: p.description ?? null, required: p.required }))}
          onClose={() => setTrying(null)}
        />
      )}
    </div>
  );
}
