import type { Dispatch, SetStateAction } from "react";
import type { McpServerConfig } from "@/wire/tools";
import { CATALOG_CATEGORIES, MCP_CATALOG, describeServer, type CatalogEntry } from "./mcpCatalog";
import type { Prerequisites } from "@/wire/tools";
import { missingHint } from "./toolsForm";

/** The catalog tab of the MCP add panel: category chips and a search box over the ready-made servers, with a warning when a program a server needs is missing. */
export function McpCatalogTab({
  servers,
  prerequisites,
  category,
  setCategory,
  filter,
  setFilter,
  pick,
}: {
  servers: Record<string, McpServerConfig>;
  prerequisites: Prerequisites | null;
  category: string;
  setCategory: Dispatch<SetStateAction<string>>;
  filter: string;
  setFilter: Dispatch<SetStateAction<string>>;
  pick: (entry: CatalogEntry) => void;
}) {
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center gap-1.5">
        {["all", ...CATALOG_CATEGORIES].map((name) => (
          <button
            key={name}
            type="button"
            onClick={() => setCategory(name)}
            className={`text-[11px] px-2 py-0.5 rounded-full border ${
              category === name ? "border-sky-500/60 bg-sky-500/10 text-sky-200" : "border-neutral-700 text-neutral-400 hover:bg-neutral-800"
            }`}
          >
            {name === "all" ? "All" : name}
          </button>
        ))}
        <input
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
          placeholder="Search"
          className="ml-auto w-36 text-xs px-2 py-0.5 rounded bg-neutral-950 border border-neutral-700 text-neutral-200"
        />
      </div>
      <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
        {MCP_CATALOG.filter(
          (entry) =>
            (category === "all" || entry.category === category) &&
            (!filter.trim() || `${entry.title} ${entry.what}`.toLowerCase().includes(filter.trim().toLowerCase())),
        ).map((entry) => {
          const already = Object.values(servers).some((s) => describeServer(s) === describeServer(entry.server));
          const missing = entry.requires && prerequisites && !prerequisites[entry.requires];
          return (
            <div key={entry.id} className="bg-neutral-800/50 border border-neutral-800 rounded-md p-3 flex flex-col gap-1">
              <div className="flex items-center justify-between">
                <span className="text-sm text-neutral-100">{entry.title}</span>
                <span className="text-[10px] uppercase tracking-wide text-neutral-500">{entry.category}</span>
              </div>
              <p className="text-xs text-neutral-400">{entry.what}</p>
              <p className="text-[11px] text-neutral-500">Needs: {entry.needs}</p>
              {missing && <p className="text-[11px] text-amber-300">{missingHint(entry.requires!, prerequisites!.os)}</p>}
              <button
                type="button"
                onClick={() => pick(entry)}
                disabled={already}
                className="mt-auto self-start text-xs px-3 py-1 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-40"
              >
                {already ? "Added" : "Set up"}
              </button>
            </div>
          );
        })}
      </div>
    </div>
  );
}
