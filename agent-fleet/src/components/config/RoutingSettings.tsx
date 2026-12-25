import { DownloadButton } from "../setup/setupApi";
import { ollamaAddressOf } from "../shared/nodeApi";
import { fetchModels } from "./configApi";
import { ModelChips } from "./ModelChips";
import type { FetchedModel, FleetConfigData, FleetConfigNode } from "@/wire/config";

/** Routing tab: the small model that picks the machine for each message. Its state lives in the Config panel, not here. */
export function RoutingSettings({ draft, setDraft, fallback, triageModels, setTriageModels }: {
  draft: FleetConfigData;
  setDraft: (next: FleetConfigData) => void;
  fallback: FleetConfigNode | undefined;
  triageModels: FetchedModel[] | null;
  setTriageModels: (models: FetchedModel[] | null) => void;
}) {
  return (
    <div className="space-y-4">
      <div>
        <label className="block text-xs uppercase tracking-wide text-neutral-500 mb-1">Routing model</label>
        <p className="text-xs text-neutral-500 mb-2">
          A small, fast model that reads each message and picks which machine should answer. It runs on the
          fallback machine{fallback ? ` (${fallback.name})` : ""}, so it must be installed there. With only one
          text machine it is not used at all.
        </p>
        <div className="flex gap-2">
          <input
            value={draft.triageModel}
            onChange={(e) => setDraft({ ...draft, triageModel: e.target.value })}
            className="flex-1 text-sm px-3 py-1.5 rounded-md bg-neutral-800 border border-neutral-700 text-neutral-200 font-mono"
          />
          {fallback && (
            <button
              type="button"
              onClick={async () => {
                const result = await fetchModels(ollamaAddressOf(fallback.url, fallback.api));
                setTriageModels("error" in result ? [] : result.models);
              }}
              className="shrink-0 text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600"
            >
              Models on {fallback.name}
            </button>
          )}
        </div>
        {triageModels && (
          <div className="mt-2">
            <ModelChips models={triageModels} current={draft.triageModel} onPick={(m) => setDraft({ ...draft, triageModel: m })} />
          </div>
        )}
        <p className="text-[11px] text-neutral-600 mt-2">A 1B to 3B model is plenty, for example llama3.2:3b or qwen2.5:1.5b.</p>
        {fallback && draft.triageModel.trim() && (
          <div className="mt-2">
            <DownloadButton compact url={ollamaAddressOf(fallback.url, fallback.api)} model={draft.triageModel.trim()} label={`Download ${draft.triageModel.trim()} onto ${fallback.name}`} />
          </div>
        )}
      </div>
      <p className="text-xs text-neutral-500">
        <strong className="text-neutral-400">Hub mode</strong> (top right) routes unpinned plan steps to the hub when set to Aggressive; when set to
        Conservative the hub gets one last try at a step after the workers have used up theirs.{" "}
        <strong className="text-neutral-400">Plan mode</strong> makes the fleet plan before it changes anything.
      </p>
    </div>
  );
}
