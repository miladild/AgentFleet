import type { Dispatch, SetStateAction } from "react";
import { ToolTry } from "./ToolTry";
import type { McpServerConfig } from "@/wire/tools";
import type { ToolConfig } from "@/wire/tools";
import type { SaveToolsSettings } from "./toolsForm";

/** The built-in tools section of the tools settings: a checkbox per tool that saves on change, and a Try button for tools that can be run from here. */
export function BuiltInTools({
  servers,
  tools,
  saving,
  onSave,
  trying,
  setTrying,
  showBuiltInDetails,
  setShowBuiltInDetails,
}: {
  servers: Record<string, McpServerConfig>;
  tools: Record<string, ToolConfig>;
  saving: boolean;
  onSave: SaveToolsSettings;
  trying: string | null;
  setTrying: Dispatch<SetStateAction<string | null>>;
  showBuiltInDetails: boolean;
  setShowBuiltInDetails: Dispatch<SetStateAction<boolean>>;
}) {
  const builtIns = Object.entries(tools).filter(([, t]) => t.source === "built-in");
  return (
    <div className="space-y-2">
      <div className="flex items-baseline justify-between">
        <h3 className="text-xs uppercase tracking-wide text-neutral-500">Built-in tools</h3>
        <button type="button" onClick={() => setShowBuiltInDetails((v) => !v)} className="text-[11px] text-sky-400 hover:underline">
          {showBuiltInDetails ? "Hide descriptions" : "Show descriptions"}
        </button>
      </div>
      <div className={showBuiltInDetails ? "space-y-1" : "grid grid-cols-2 gap-x-4 gap-y-1"}>
        {builtIns.map(([name, tool]) => (
          <label key={name} className="flex items-start gap-2 text-xs text-neutral-300" title={tool.description}>
            <input
              type="checkbox"
              className="mt-0.5"
              checked={tool.enabled}
              disabled={saving}
              onChange={() => onSave(servers, { ...tools, [name]: { ...tool, enabled: !tool.enabled } })}
            />
            <span className="min-w-0 flex-1">
              <span className="font-mono text-neutral-200">{name}</span>
              {tool.enabled && !["propose_plan", "get_plan", "record_decision", "search_context"].includes(name) && (
                <button type="button" onClick={(e) => { e.preventDefault(); setTrying(trying === name ? null : name); }} className="ml-2 text-[11px] text-sky-400 hover:underline">
                  Try
                </button>
              )}
              {showBuiltInDetails && <span className="block text-neutral-500">{tool.description}</span>}
            </span>
          </label>
        ))}
      </div>
      {trying && builtIns.some(([name]) => name === trying) && (
        <ToolTry name={trying} parameters={tools[trying]?.parameters ?? []} onClose={() => setTrying(null)} />
      )}
    </div>
  );
}
