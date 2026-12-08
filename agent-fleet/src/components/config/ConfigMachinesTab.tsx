import { AddMachine } from "./AddMachine";
import { MachineCard } from "./MachineCard";
import type { FleetConfigData } from "@/wire/config";
import type { FleetConfigState } from "./useFleetConfig";

/** The machine cards, one per machine, and the form that adds one. */
export function ConfigMachinesTab({ config, draft }: { config: FleetConfigState; draft: FleetConfigData }) {
  const { statuses, feedback, fallback, saving, setDraft, setNode, contextSaved, reloadConfig, save } = config;
  return (
    <div className="space-y-3">
      <p className="text-xs text-neutral-500">
        Each machine runs one model and has a role. The router sends hard work to heavy machines,
        ordinary work to standard ones, and quick questions to light ones. Changes apply when saved.
      </p>
      {draft.nodes.map((node, i) => (
        <MachineCard
          key={i}
          node={node}
          index={i}
          status={statuses.find((s) => s.name === node.name)}
          feedback={feedback.find((f) => f.node === node.name)}
          version={draft.version}
          defaultContextLength={draft.defaultContextLength}
          attemptLimit={{ fleetWide: draft.limitsInEffect?.attemptMinutes, range: draft.limitRanges?.attemptMinutes }}
          fallbackNodeName={fallback?.name ?? null}
          onContextSaved={contextSaved}
          onReload={() => void reloadConfig()}
          canRemove={draft.nodes.length > 1 && !node.fallback}
          onChange={(next) => setNode(i, next)}
          onRemove={() => setDraft({ ...draft, nodes: draft.nodes.filter((_, j) => j !== i) })}
          onMakeFallback={() => setDraft({ ...draft, nodes: draft.nodes.map((n, j) => ({ ...n, fallback: j === i })) })}
        />
      ))}
      <AddMachine nodes={draft.nodes} saving={saving} onAdd={(node) => save({ ...draft, nodes: [...draft.nodes, node] })} />
    </div>
  );
}
