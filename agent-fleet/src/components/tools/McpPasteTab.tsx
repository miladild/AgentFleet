import type { Dispatch, SetStateAction } from "react";
import { describeServer } from "./mcpCatalog";
import { parsePastedServers } from "./mcpImportParse";

/** The paste tab of the MCP add panel: previews the servers found in a pasted JSON block and adds them once the paste is valid. */
export function McpPasteTab({
  pasted,
  setPasted,
  pastedPreview,
  addPasted,
  saving,
}: {
  pasted: string;
  setPasted: Dispatch<SetStateAction<string>>;
  pastedPreview: ReturnType<typeof parsePastedServers> | null;
  addPasted: () => Promise<void>;
  saving: boolean;
}) {
  return (
    <div className="space-y-2">
      <p className="text-xs text-neutral-500">
        Paste a server entry from a README, VS Code&apos;s <code>mcp.json</code>, or a Claude or Cursor config. Both
        <code> &quot;servers&quot;</code> and <code>&quot;mcpServers&quot;</code> work.
      </p>
      <textarea
        value={pasted}
        onChange={(e) => setPasted(e.target.value)}
        rows={8}
        placeholder={'{\n  "servers": {\n    "context7": { "type": "http", "url": "https://mcp.context7.com/mcp" }\n  }\n}'}
        className="w-full text-xs px-2 py-1.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200 font-mono"
      />
      {pastedPreview && !pastedPreview.error && (
        <ul className="text-xs text-neutral-400 space-y-0.5">
          {Object.entries(pastedPreview.servers).map(([name, server]) => (
            <li key={name}>
              <span className="font-mono text-neutral-200">{name}</span> ({server.type}) {describeServer(server)}
            </li>
          ))}
        </ul>
      )}
      {pastedPreview?.error && <p className="text-xs text-amber-300">{pastedPreview.error}</p>}
      <button
        type="button"
        onClick={addPasted}
        disabled={saving || !pastedPreview || !!pastedPreview.error}
        className="text-xs px-3 py-1.5 rounded-md bg-emerald-600/20 text-emerald-300 border border-emerald-600/40 hover:bg-emerald-600/30 disabled:opacity-40"
      >
        Add and save
      </button>
    </div>
  );
}
