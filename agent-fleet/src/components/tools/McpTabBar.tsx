/** The four tabs of the MCP add panel: the ready-made list, import from other apps, the custom form and pasted mcp.json. */
export type McpTab = "catalog" | "custom" | "paste" | "import";

/** The four ways to add an MCP server, as a tab strip. */
export function McpTabBar({
  tab,
  customLabel,
  onSelect,
}: {
  tab: McpTab;
  customLabel: string;
  onSelect: (tab: McpTab) => void;
}) {
  return (
    <div className="flex border-b border-neutral-700 text-xs">
      {([
        ["catalog", "Pick from a list"],
        ["import", "From your other apps"],
        ["custom", customLabel],
        ["paste", "Paste mcp.json"],
      ] as const).map(([key, label]) => (
        <button
          key={key}
          type="button"
          onClick={() => onSelect(key)}
          className={`px-3 py-2 ${tab === key ? "text-neutral-100 border-b-2 border-sky-400" : "text-neutral-500 hover:text-neutral-300"}`}
        >
          {label}
        </button>
      ))}
    </div>
  );
}
