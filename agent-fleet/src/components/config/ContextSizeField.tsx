import { formatFitSize } from "../models/fitPresentation";
import { apiOf, isOllamaApi } from "../shared/nodeApi";
import type { FleetConfigNode } from "@/wire/config";
import { LimitNumberField } from "./LimitNumberField";
import { CONTEXT_SIZES } from "./machineCardModel";
import { CONTEXT_LENGTH_LABEL, CONTEXT_LENGTH_RANGE, contextLengthError, rangeHint } from "./runLimitsModel";

/** The context size a Strata server was started with. The fleet cannot set or read it, so the owner enters the same figure here. */
function ServerContextField({ node, index, onChange }: { node: FleetConfigNode; index: number; onChange: (node: FleetConfigNode) => void }) {
  return (
    <LimitNumberField
      id={`machine-${index}-context-length`}
      label={CONTEXT_LENGTH_LABEL}
      unit={CONTEXT_LENGTH_RANGE.unit}
      value={node.contextLength}
      placeholder="Not set"
      hints={[
        `Enter the context size Strata was started with, so that plan prompts are sized for it. This does not change the server. Allowed: ${rangeHint(CONTEXT_LENGTH_RANGE)}.`,
      ]}
      error={contextLengthError(node.contextLength)}
      onChange={(contextLength) => onChange({ ...node, contextLength })}
    />
  );
}

/** The context size a machine's requests may use: a default, a fixed size, and a link to measure what fits. */
export function ContextSizeField({
  node,
  index,
  defaultContextLength,
  onChange,
  onMeasure,
}: {
  node: FleetConfigNode;
  index: number;
  defaultContextLength: number;
  onChange: (node: FleetConfigNode) => void;
  onMeasure: () => void;
}) {
  if (apiOf(node.api) === "strata") return <ServerContextField node={node} index={index} onChange={onChange} />;

  // Magnitude, Junie Local and OpenAI-compatible servers set their own context size, so there is nothing here to choose.
  if (!isOllamaApi(node.api)) {
    const engine = apiOf(node.api);
    return (
      <p className="text-[11px] text-neutral-600">
        Context size: set on the server itself
        {engine === "magnitude" && (
          <>
            {" "}(for Magnitude, with its <span className="font-mono">models context</span> command)
          </>
        )}
        {engine === "junie" && " (for Junie Local, in its server settings)"}.
      </p>
    );
  }

  return (
    <div>
      <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Most context (tokens)</label>
      <div className="flex items-center gap-2">
        <select
          value={node.contextLength ?? ""}
          onChange={(e) => onChange({ ...node, contextLength: e.target.value ? Number(e.target.value) : null })}
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          <option value="">Default ({formatFitSize(defaultContextLength)})</option>
          {CONTEXT_SIZES.map((size) => (
            <option key={size} value={size}>
              {size / 1024}K
            </option>
          ))}
        </select>
        {!node.vision && (
          <button type="button" onClick={onMeasure} className="shrink-0 text-[11px] text-sky-300 hover:underline">
            Measure context fit
          </button>
        )}
        <span className="text-[11px] text-neutral-600">
          Each request asks for what it needs, up to this. Lower it if this machine&apos;s model spills out of graphics memory
          (slow answers); raise it for long files.
        </span>
      </div>
    </div>
  );
}
