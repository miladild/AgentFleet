"use client";

import type { Machine } from "@/wire/machines";
import { Icon } from "../ui/icons";
import { cx } from "../ui/cx";
import { capacityScale, formatGb, hardwareSourceText, machineDomId, orderedModels, sameModel, sizeGb } from "./machinesModel";
import { ModelBarRow } from "./ModelBarRow";

/** The tone of a machine's dot: answering, not answering, or not contacted on purpose. */
export function machineTone(machine: Machine): "ready" | "down" | "off" | "unknown" {
  if (machine.turnedOff) return "off";
  if (machine.reachable === true) return "ready";
  if (machine.reachable === false) return "down";
  return "unknown";
}

/** Whether the machine answered, in words. */
export function reachText(machine: Machine): string {
  if (machine.turnedOff) return "Turned off by its setting";
  if (machine.reachable === true) return "Ollama answering";
  if (machine.reachable === false) return "Not reachable";
  return "Models not listed";
}

/** The graphics cards and memory, or a skeleton while they are read, or why they are not known. */
function HardwareStrip({ machine }: { machine: Machine }) {
  const hardware = machine.hardware;
  if (hardware.state === "checking") {
    return (
      <div className="mx-hw mx-hw-checking" role="status">
        <span className="mx-skeleton mx-skeleton-wide" />
        <span className="mx-skeleton" />
        <span className="mx-hw-note">{hardwareSourceText(hardware)}</span>
      </div>
    );
  }
  if (hardware.state !== "known") {
    return (
      <div className={cx("mx-hw mx-hw-missing", hardware.state === "failed" && "mx-hw-failed")}>
        <Icon name={hardware.state === "failed" ? "alert" : "help"} size={15} />
        <div>
          <p className="mx-hw-unknown-title">{hardware.state === "failed" ? "Hardware could not be read" : "Hardware unknown"}</p>
          <p className="mx-hw-note">{hardwareSourceText(hardware)} The bars below compare the models by size only.</p>
        </div>
      </div>
    );
  }
  const gpuNames = hardware.gpus.length === 0 ? "No graphics card found" : hardware.gpus.map((gpu) => gpu.name).join(" + ");
  return (
    <div className="mx-hw">
      <p className="mx-gpu" title={gpuNames}>
        <Icon name="chip" size={15} />
        <span>{gpuNames}</span>
      </p>
      <dl className="mx-stats">
        <div className="mx-stat mx-stat-vram">
          <dt>VRAM</dt>
          <dd>{formatGb(hardware.vramGb)}</dd>
        </div>
        <div className="mx-stat mx-stat-ram">
          <dt>RAM</dt>
          <dd>{formatGb(hardware.ramGb)}</dd>
        </div>
        <div className="mx-stat">
          <dt>Read</dt>
          <dd className="mx-stat-source">{hardware.source === "this-computer" ? "this computer" : "over SSH"}</dd>
        </div>
      </dl>
      {hardware.reason && <p className="mx-hw-note">{hardware.reason}</p>}
    </div>
  );
}

/** The scale above the model bars: where the VRAM line and the end of RAM fall. */
function BarScale({ machine, scaleGb }: { machine: Machine; scaleGb: number }) {
  const { vramGb, ramGb, state } = machine.hardware;
  if (state !== "known" || vramGb === null) {
    return <div className="mx-scale" aria-hidden="true"><span style={{ right: 0 }}>{formatGb(scaleGb)}</span></div>;
  }
  const vramPct = Math.min(100, (vramGb / scaleGb) * 100);
  const endPct = Math.min(100, ((vramGb + (ramGb ?? 0)) / scaleGb) * 100);
  return (
    <div className="mx-scale" aria-hidden="true">
      {vramGb > 0 && (
        <span className={cx("mx-scale-vram", vramPct < 30 && "mx-scale-after")} style={{ left: `${vramPct}%` }}>VRAM {formatGb(vramGb)}</span>
      )}
      {ramGb !== null && endPct - vramPct > 30 && (
        <span className="mx-scale-ram" style={{ left: `${endPct}%` }}>VRAM + RAM {formatGb(vramGb + ramGb)}</span>
      )}
    </div>
  );
}

/** One machine: its entries, whether it answers, its graphics cards and memory, and every model it has. */
export function MachineCard({ machine, focusModel, focused }: { machine: Machine; focusModel: string | null; focused: boolean }) {
  const [first, ...others] = machine.nodes;
  const models = machine.models ? orderedModels(machine.models) : null;
  const scaleGb = capacityScale(machine.hardware, (models ?? []).map((model) => model.sizeBytes));
  const onDisk = models?.reduce((sum, model) => sum + model.sizeBytes, 0) ?? 0;
  const headingId = `${machineDomId(machine)}-title`;
  const tone = machineTone(machine);

  return (
    <section id={machineDomId(machine)} className="mx-card" aria-labelledby={headingId} data-focused={focused || undefined}>
      <header className="mx-card-head">
        <span className={cx("fleet-dot", `fleet-dot-${tone}`)} aria-hidden="true" />
        <h3 id={headingId} className="mx-card-title" tabIndex={-1}>{first.name}</h3>
        {others.map((node) => (
          <span key={node.name} className="mx-also" title="Another entry in the fleet config that uses this same server">
            + {node.name}{node.vision ? " (vision" + (node.turnedOff ? ", off)" : ")") : node.turnedOff ? " (off)" : ""}
          </span>
        ))}
        {machine.thisComputer && <span className="ui-pill ui-pill-blue">This computer</span>}
        <span className={cx("mx-reach", `mx-reach-${tone}`)}>{reachText(machine)}</span>
      </header>

      <HardwareStrip machine={machine} />

      {machine.missing.length > 0 && (
        <ul className="mx-missing" aria-label="Configured but not installed">
          {machine.missing.map((entry) => {
            const off = machine.nodes.find((node) => node.name === entry.node)?.turnedOff ?? false;
            return (
              <li key={entry.node} className={cx("mx-missing-row", off && "mx-missing-off")} data-model={entry.model} tabIndex={-1}
                data-focused={focusModel === entry.model || undefined}>
                <Icon name="alert" size={15} />
                <span>
                  <strong>{entry.node}</strong> is set to use <span className="mx-mono">{entry.model}</span>, which is not installed here
                  {off ? " (that entry is turned off)." : "."}
                </span>
              </li>
            );
          })}
        </ul>
      )}

      {models === null ? (
        <p className="mx-problem">{machine.modelsProblem ?? "The installed models could not be read."}</p>
      ) : models.length === 0 ? (
        <p className="mx-problem">No models installed.</p>
      ) : (
        <div className="mx-models-wrap">
          <div className="mx-models-head">
            <h4 className="ui-heading">
              {models.length} {models.length === 1 ? "model" : "models"}
              <span className="mx-muted">{formatGb(sizeGb(onDisk))} on disk</span>
            </h4>
            <BarScale machine={machine} scaleGb={scaleGb} />
          </div>
          <ul className="mx-models">
            {models.map((model) => (
              <ModelBarRow key={model.name} model={model} hardware={machine.hardware} scaleGb={scaleGb} focused={focusModel !== null && sameModel(model.name, focusModel)} />
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}

