import { useState } from "react";
import { DownloadButton } from "../setup/setupApi";
import { FitProbe } from "../models/FitProbe";
import { formatFitSize } from "../models/fitPresentation";
import { TURNED_OFF_HINT, roleOf, statusTone, withRole, type StatusTone } from "../shared/visionPresentation";
import { type FeedbackCount, type FetchedModel, type FleetConfigNode, type NodeStatus } from "./configTypes";
import { fetchModels, normalizeNodeAddress } from "./configApi";
import { NODE_ROLES, unreachableHint } from "./configConstants";
import { ModelChips } from "./ModelChips";
import { MachineStyleSettings } from "./MachineStyleSettings";
import { MachineWorkspace } from "./MachineWorkspace";

export function MachineCard({
  node,
  index,
  status,
  feedback,
  canRemove,
  onChange,
  onRemove,
  onMakeFallback,
  version,
  defaultContextLength,
  onContextSaved,
  onReload,
  fallbackNodeName,
}: {
  node: FleetConfigNode;
  index: number;
  status?: NodeStatus;
  feedback?: FeedbackCount;
  canRemove: boolean;
  onChange: (node: FleetConfigNode) => void;
  onRemove: () => void;
  onMakeFallback: () => void;
  version: string;
  defaultContextLength: number;
  fallbackNodeName: string | null;
  onContextSaved: (nodeName: string, contextLength: number, version: string) => void;
  onReload: () => void;
}) {
  const [models, setModels] = useState<FetchedModel[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [checking, setChecking] = useState(false);
  const [open, setOpen] = useState(false);
  const [fitOpen, setFitOpen] = useState(false);
  const [fitMeasureSignal, setFitMeasureSignal] = useState(0);

  async function check() {
    setChecking(true);
    setError(null);
    const result = await fetchModels(node.url);
    setChecking(false);
    if ("error" in result) setError(result.error);
    else setModels(result.models);
  }

  const tone: StatusTone = statusTone(status);
  const dot = { ready: "bg-emerald-400", warn: "bg-amber-400", down: "bg-red-500", off: "bg-neutral-500", unknown: "bg-neutral-600" }[tone];
  const dotTitle = !status
    ? "not checked yet (new or just saved)"
    : tone === "off"
      ? "turned off by its Vision machine setting"
      : status.ready
        ? "ready to answer"
        : status.reachable
          ? status.listsModels
            ? "model listed, but it did not answer"
            : "reachable, but the model is not installed there"
          : "not reachable";

  return (
    <div className="bg-neutral-800/60 border border-neutral-700 rounded-md p-3 space-y-2">
      <div className="flex items-center gap-2">
        <span className={`w-2 h-2 rounded-full shrink-0 ${dot}`} title={dotTitle} />
        <input
          value={node.name}
          onChange={(e) => onChange({ ...node, name: e.target.value.toLowerCase() })}
          aria-label="Name"
          className="w-32 text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-100 font-mono"
        />
        <select
          value={roleOf(node)}
          onChange={(e) => onChange(withRole(node, e.target.value))}
          aria-label="Role"
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          {NODE_ROLES.map((role) => (
            <option key={role.value} value={role.value}>
              {role.label} - {role.hint}
            </option>
          ))}
        </select>
        <span className="text-xs font-mono text-neutral-400 truncate" title={node.model}>
          {node.model || "(no model)"}
        </span>
        {feedback && feedback.up + feedback.down > 0 && (
          <span className="text-[11px] text-neutral-500 whitespace-nowrap" title="Thumbs up and down on this machine's answers in the chat">
            👍 {feedback.up} · 👎 {feedback.down}
          </span>
        )}
        <label
          className={`ml-auto flex items-center gap-1 text-[11px] text-neutral-400 ${node.vision ? "opacity-40" : ""}`}
          title="Answers when routing fails, finishes tool rounds, and stands in when another machine is down. Routing runs on this machine."
        >
          <input type="radio" name="fallback-node" checked={node.fallback} disabled={node.vision} onChange={onMakeFallback} />
          fallback
        </label>
        <button type="button" onClick={() => setOpen((v) => !v)} className="text-[11px] text-sky-400 hover:underline">
          {open ? "Less" : "Edit"}
        </button>
        <button
          type="button"
          onClick={onRemove}
          disabled={!canRemove}
          title={node.fallback ? "Make another machine the fallback first" : canRemove ? "Remove this machine" : "A fleet needs at least one machine"}
          className="text-[11px] text-red-400 hover:text-red-300 disabled:opacity-30"
        >
          Remove
        </button>
      </div>
      {tone === "off" && <p className="text-[11px] text-neutral-400">{TURNED_OFF_HINT}</p>}
      {status && (tone === "warn" || tone === "down") && (
        <div className="space-y-1">
          <p className="text-[11px] text-amber-300">
            {status.reachable && status.listsModels
              ? `The model is listed, but it did not answer a small test request${status.reason ? ` (${status.reason})` : ""}. Fleet will check again in a few minutes.`
              : status.reachable
                ? `Reachable, but ${node.model} is not downloaded there yet. Download it, or pick an installed model under Edit.`
                : unreachableHint}
          </p>
          {status.reachable && !status.listsModels && <DownloadButton compact url={node.url} model={node.model} />}
        </div>
      )}
      <FitProbe
        node={node}
        version={version}
        defaultContextLength={defaultContextLength}
        fallbackNodeName={fallbackNodeName}
        open={fitOpen}
        measureSignal={fitMeasureSignal}
        onOpenChange={setFitOpen}
        onContextSaved={(contextLength, nextVersion) => onContextSaved(node.name, contextLength, nextVersion)}
        onReload={onReload}
      />
      {open && (
        <div className="space-y-2 pt-1">
          <div>
            <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Address</label>
            <div className="flex gap-2">
              <input
                value={node.url}
                onChange={(e) => onChange({ ...node, url: e.target.value })}
                onBlur={() => onChange({ ...node, url: normalizeNodeAddress(node.url) })}
                placeholder="http://host:11434/v1"
                className="flex-1 text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300 font-mono"
              />
              <button
                type="button"
                onClick={check}
                disabled={checking}
                className="shrink-0 text-xs px-2 py-1 rounded bg-neutral-700 text-neutral-200 border border-neutral-600 hover:bg-neutral-600 disabled:opacity-50"
              >
                {checking ? "Checking..." : "Check and list models"}
              </button>
            </div>
            {error && <p className="text-[11px] text-red-400 mt-1">{error}</p>}
          </div>
          {models && <ModelChips models={models} current={node.model} onPick={(model) => onChange({ ...node, model })} />}
          <div className="flex gap-2">
            <div className="flex-1">
              <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Model</label>
              <input
                value={node.model}
                onChange={(e) => onChange({ ...node, model: e.target.value })}
                className="w-full text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300 font-mono"
              />
            </div>
            <div className="flex-1">
              <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Note (for you)</label>
              <input
                value={node.purpose}
                onChange={(e) => onChange({ ...node, purpose: e.target.value })}
                className="w-full text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-300"
              />
            </div>
          </div>
          <div>
            <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Most context (tokens)</label>
            <div className="flex items-center gap-2">
              <select
                value={node.contextLength ?? ""}
                onChange={(e) => onChange({ ...node, contextLength: e.target.value ? Number(e.target.value) : null })}
                className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
              >
                <option value="">Default ({formatFitSize(defaultContextLength)})</option>
                {[8192, 12288, 16384, 24576, 32768, 65536, 131072].map((size) => (
                  <option key={size} value={size}>
                    {size / 1024}K
                  </option>
                ))}
              </select>
              {!node.vision && node.api?.toLowerCase() !== "openai" && (
                <button
                  type="button"
                  onClick={() => {
                    setFitOpen(true);
                    setFitMeasureSignal((current) => current + 1);
                  }}
                  className="shrink-0 text-[11px] text-sky-300 hover:underline"
                >
                  Measure context fit
                </button>
              )}
              <span className="text-[11px] text-neutral-600">
                Each request asks for what it needs, up to this. Lower it if this machine&apos;s model spills out of graphics memory
                (slow answers); raise it for long files.
              </span>
            </div>
          </div>
          <MachineStyleSettings node={node} onChange={onChange} />
          <MachineWorkspace node={node} onChange={onChange} />
          <p className="text-[10px] text-neutral-600">Machine {index + 1}</p>
        </div>
      )}
    </div>
  );
}
