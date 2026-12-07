import type { Dispatch, SetStateAction } from "react";
import { ToolTry } from "./ToolTry";
import type { McpServerConfig } from "@/wire/tools";
import { describeServer } from "./mcpCatalog";
import type { McpStatus, ToolConfig } from "@/wire/tools";

function StatusBadge({ server, status }: { server: McpServerConfig; status?: McpStatus }) {
  if (!server.enabled) return <span className="text-[11px] text-neutral-500">off</span>;
  if (!status) return <span className="text-[11px] text-amber-300">not connected yet, press Save</span>;
  if (status.connected) return <span className="text-[11px] text-emerald-400">connected, {status.toolCount} tools</span>;
  return <span className="text-[11px] text-red-400">failed to start</span>;
}

/** The configured MCP servers with their connection status, on/off, edit and remove actions, and each server's own tools. */
export function McpServerList({
  servers,
  statuses,
  tools,
  saving,
  onSave,
  edit,
  expanded,
  setExpanded,
  trying,
  setTrying,
}: {
  servers: Record<string, McpServerConfig>;
  statuses: McpStatus[];
  tools: Record<string, ToolConfig>;
  saving: boolean;
  onSave: (servers: Record<string, McpServerConfig>, tools: Record<string, ToolConfig>) => Promise<boolean>;
  edit: (name: string) => void;
  expanded: Record<string, boolean>;
  setExpanded: Dispatch<SetStateAction<Record<string, boolean>>>;
  trying: string | null;
  setTrying: Dispatch<SetStateAction<string | null>>;
}) {
  const serverTools = (name: string) => Object.entries(tools).filter(([, t]) => t.source === name);
  return (
    <div className="space-y-2">
      <div className="flex items-baseline justify-between">
        <h3 className="text-xs uppercase tracking-wide text-neutral-500">MCP servers</h3>
        <span className="text-[11px] text-neutral-500">Changes apply when saved. No restart.</span>
      </div>
      <p className="text-xs text-neutral-500">
        Extra tools from MCP servers, shared by this chat, plan runs and <code>@fleet</code> in VS Code.
      </p>

      {Object.keys(servers).length === 0 && <p className="text-xs text-neutral-600">None yet. Pick one below.</p>}
      {Object.entries(servers).map(([name, server]) => {
        const status = statuses.find((s) => s.name === name);
        const own = serverTools(name);
        return (
          <div key={name} className="bg-neutral-800/60 border border-neutral-700 rounded-md p-3 space-y-1.5">
            <div className="flex items-center gap-3">
              <span className="font-mono text-sm text-neutral-100">{name}</span>
              <span className="text-[10px] uppercase tracking-wide text-neutral-500">{server.type}</span>
              <StatusBadge server={server} status={status} />
              <div className="ml-auto flex items-center gap-3 text-xs">
                <button type="button" disabled={saving} onClick={() => onSave({ ...servers, [name]: { ...server, enabled: !server.enabled } }, tools)} className="text-neutral-300 hover:text-white disabled:opacity-40">
                  {server.enabled ? "Turn off" : "Turn on"}
                </button>
                <button type="button" onClick={() => edit(name)} className="text-neutral-300 hover:text-white">
                  Edit
                </button>
                <button
                  type="button"
                  disabled={saving}
                  onClick={() => {
                    const { [name]: _removed, ...rest } = servers;
                    void onSave(rest, tools);
                  }}
                  className="text-red-400 hover:text-red-300 disabled:opacity-40"
                >
                  Remove
                </button>
              </div>
            </div>
            <div className="text-[11px] font-mono text-neutral-500 break-all">{describeServer(server)}</div>
            {status && !status.connected && status.error && (
              <pre className="text-[11px] text-red-300 whitespace-pre-wrap break-words max-h-32 overflow-y-auto bg-neutral-950 rounded p-2">{status.error}</pre>
            )}
            {own.length > 0 && (
              <div>
                <button type="button" onClick={() => setExpanded((e) => ({ ...e, [name]: !e[name] }))} className="text-[11px] text-sky-400 hover:underline">
                  {expanded[name] ? "Hide" : "Show"} its {own.length} tools ({own.filter(([, t]) => t.enabled).length} on)
                </button>
                {expanded[name] && (
                  <div className="mt-1 space-y-1">
                    {own.map(([toolName, tool]) => (
                      <label key={toolName} className="flex items-start gap-2 text-xs text-neutral-300">
                        <input
                          type="checkbox"
                          className="mt-0.5"
                          checked={tool.enabled}
                          disabled={saving}
                          onChange={() => onSave(servers, { ...tools, [toolName]: { ...tool, enabled: !tool.enabled } })}
                        />
                        <span className="min-w-0 flex-1">
                          <span className="font-mono text-neutral-200">{toolName}</span>
                          {tool.enabled && (
                            <button type="button" onClick={(e) => { e.preventDefault(); setTrying(trying === toolName ? null : toolName); }} className="ml-2 text-[11px] text-sky-400 hover:underline">
                              Try
                            </button>
                          )}
                          <span className="text-neutral-500 line-clamp-2" title={tool.description}>{tool.description}</span>
                          {trying === toolName && <ToolTry name={toolName} parameters={tool.parameters ?? []} onClose={() => setTrying(null)} />}
                        </span>
                      </label>
                    ))}
                  </div>
                )}
              </div>
            )}
          </div>
        );
      })}
    </div>
  );
}
