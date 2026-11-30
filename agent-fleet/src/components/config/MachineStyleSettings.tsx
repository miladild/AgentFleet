import { VISION_MODES, effectiveVisionMode, normalizeVisionMode } from "../shared/visionPresentation";
import { STYLE_LEVELS } from "./configConstants";
import type { FleetConfigNode } from "./configTypes";

/** The settings grid of a machine: its reply and coding styles, vision mode, thinking, and the notes that explain them. */
export function MachineStyleSettings({ node, onChange }: { node: FleetConfigNode; onChange: (node: FleetConfigNode) => void }) {
  return (
    <div className="grid grid-cols-2 gap-3">
      <div>
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Caveman response style</label>
        <select
          value={node.caveman ?? "off"}
          onChange={(e) => onChange({ ...node, caveman: e.target.value })}
          aria-label="Caveman response style"
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          {STYLE_LEVELS.map((level) => <option key={level} value={level}>{level[0].toUpperCase() + level.slice(1)}</option>)}
        </select>
      </div>
      <div>
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Ponytail coding style</label>
        <select
          value={node.ponytail ?? "off"}
          onChange={(e) => onChange({ ...node, ponytail: e.target.value })}
          aria-label="Ponytail coding style"
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          {STYLE_LEVELS.map((level) => <option key={level} value={level}>{level[0].toUpperCase() + level.slice(1)}</option>)}
        </select>
      </div>
      {node.vision && (
        <div>
          <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Vision machine</label>
          <select
            value={effectiveVisionMode(node)}
            onChange={(e) => onChange({ ...node, visionMode: normalizeVisionMode(e.target.value) ?? "ondemand" })}
            aria-label="Vision machine"
            className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
          >
            {VISION_MODES.map((mode) => (
              <option key={mode.value} value={mode.value}>
                {mode.label} - {mode.hint}
              </option>
            ))}
          </select>
        </div>
      )}
      <div>
        <label className="block text-[10px] uppercase tracking-wide text-neutral-500 mb-0.5">Thinking</label>
        <select
          value={node.thinking ?? "off"}
          onChange={(e) => onChange({ ...node, thinking: e.target.value })}
          aria-label="Thinking"
          className="text-xs px-2 py-1 rounded bg-neutral-900 border border-neutral-700 text-neutral-200"
        >
          <option value="off">Off (recommended)</option>
          <option value="model">Model&apos;s own</option>
        </select>
      </div>
      <p className="col-span-2 text-[10px] text-neutral-600">Thinking: a small model that thinks before it answers can spend its whole answer on it and write nothing (measured on a 9B worker: one turn in three). Off tells it to answer directly. Choose Model&apos;s own only for a machine whose model works better thinking.</p>
      <p className="col-span-2 text-[10px] text-neutral-600">Caveman controls reply brevity; Ponytail controls coding minimalism. Lite is light, Full is stronger, and Ultra is strongest. The selected style follows a request through fallback, so match levels across machines for consistent handoffs.</p>
    </div>
  );
}
