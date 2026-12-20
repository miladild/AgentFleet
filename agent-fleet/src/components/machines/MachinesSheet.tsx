"use client";

import type { Machine } from "@/wire/machines";
import { useEffect, useRef } from "react";
import { openPanel, usePanel } from "../panels/panelStore";
import { formatTime } from "../shared/textFormat";
import { Button } from "../ui/Button";
import { cx } from "../ui/cx";
import { Icon } from "../ui/icons";
import { Sheet, SheetBody } from "../ui/Sheet";
import { MachineCard, machineTone, reachText } from "./MachineCard";
import { FitTag } from "./ModelBarRow";
import { formatGb, machineDomId, machineOfNode, sameModel, sharedScale } from "./machinesModel";
import { useMachineInventory } from "./useMachineInventory";

/** Opens the machines panel, optionally with one entry's machine and one model brought into view. */
export function openMachines(machine?: string | null, model?: string | null) {
  openPanel("machines", { machine: machine ?? null, model: model ?? null });
}

/** A button that opens the machines panel. */
export function MachinesModelsButton({ className }: { className?: string }) {
  return (
    <Button size="sm" icon="chip" className={className} title="Every machine's graphics card, memory and installed models" onClick={() => openMachines()}>
      Compare machines
    </Button>
  );
}

const prefersReducedMotion = () => typeof window !== "undefined" && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

/** Scrolls an element into the middle of the view and gives it focus. */
function bringIntoView(element: HTMLElement | null) {
  if (!element) return;
  element.scrollIntoView({ block: "center", behavior: prefersReducedMotion() ? "auto" : "smooth" });
  element.focus({ preventScroll: true });
}

/** One machine in the overview: a tile with its graphics memory and RAM drawn to the same scale as every other machine. */
function OverviewTile({ machine, scaleGb, onPick }: { machine: Machine; scaleGb: number; onPick: () => void }) {
  const { hardware } = machine;
  const known = hardware.state === "known" && hardware.vramGb !== null;
  const vramPct = known ? (hardware.vramGb! / scaleGb) * 100 : 0;
  const ramPct = known ? ((hardware.ramGb ?? 0) / scaleGb) * 100 : 0;
  const fleetModels = machine.nodes.filter((node) => !node.turnedOff);
  const missing = machine.missing.filter((entry) => fleetModels.some((node) => node.name === entry.node));
  const gpu = hardware.state === "checking"
    ? "Reading..."
    : known
      ? (hardware.gpus.length === 0 ? "No graphics card" : hardware.gpus.map((card) => card.name.replace(/^NVIDIA (GeForce )?/, "")).join(" + "))
      : hardware.state === "failed" ? "Could not be read" : "Hardware unknown";
  const tone = machineTone(machine);
  return (
    <li>
      <button type="button" className="mx-tile" onClick={onPick}>
        <span className="mx-tile-head">
          <span className={cx("fleet-dot", `fleet-dot-${tone}`)} aria-hidden="true" />
          <span className="mx-tile-name">{machine.nodes[0].name}</span>
          {machine.nodes.length > 1 && <span className="mx-tile-more">+{machine.nodes.length - 1}</span>}
        </span>
        <span className="mx-tile-gpu" title={gpu}>{gpu}</span>
        <span className={cx("mx-cap", !known && "mx-cap-unknown")} aria-hidden="true">
          {known && vramPct > 0 && <span className="mx-cap-vram" style={{ width: `${vramPct}%` }} />}
          {known && ramPct > 0 && <span className="mx-cap-ram" style={{ width: `${ramPct}%` }} />}
        </span>
        <span className="mx-tile-nums">
          <span><b>{known ? formatGb(hardware.vramGb) : "?"}</b> VRAM</span>
          <span><b>{known && hardware.ramGb !== null ? formatGb(hardware.ramGb) : "?"}</b> RAM</span>
          <span><b>{machine.models?.length ?? "?"}</b> models</span>
        </span>
        <span id={`${machineDomId(machine)}-tile`} className={cx("mx-tile-state", missing.length > 0 && "mx-tile-warn")}>
          {missing.length > 0 ? (
            <><Icon name="alert" size={12} /> Fleet model not installed</>
          ) : (
            reachText(machine)
          )}
        </span>
      </button>
    </li>
  );
}

/** The key to the bars: what each colour and mark means. */
function Legend() {
  return (
    <div className="mx-legend" aria-label="How to read the bars" role="group">
      <span className="mx-legend-item"><span className="mx-swatch mx-swatch-vram" aria-hidden="true" />VRAM</span>
      <span className="mx-legend-item"><span className="mx-swatch mx-swatch-ram" aria-hidden="true" />RAM</span>
      <FitTag fit="fits" />
      <FitTag fit="tight" />
      <FitTag fit="spills" />
      <FitTag fit="too-big" />
      <span className="mx-legend-note">Bars show the model file; the context needs room on top.</span>
    </div>
  );
}

function SkeletonCards() {
  return (
    <div className="mx-cards" aria-hidden="true">
      {[0, 1].map((index) => (
        <div key={index} className="mx-card mx-card-skeleton">
          <span className="mx-skeleton mx-skeleton-wide" />
          <span className="mx-skeleton" />
          <span className="mx-skeleton mx-skeleton-bar" />
          <span className="mx-skeleton mx-skeleton-bar" />
        </div>
      ))}
    </div>
  );
}

/**
 * The machines panel: every machine of the fleet side by side (graphics card, VRAM, RAM, whether it answers) and, per machine,
 * every installed model with its size drawn against that machine's memory, the models the fleet uses marked and a configured
 * model that is missing flagged. Opened from a model name, it brings that machine and model into view.
 */
export function MachinesSheet() {
  const { open, zIndex, close, machine: focusNode, model: focusModel } = usePanel("machines");
  const { data, error, loading, refresh } = useMachineInventory(open);
  const bodyRef = useRef<HTMLDivElement>(null);
  const broughtFor = useRef<string | null>(null);

  const machines = data?.machines ?? [];
  const focusMachine = machineOfNode(machines, focusNode);

  // Once the machines are there, bring the machine and model it was opened for into view (once per opening).
  useEffect(() => {
    if (!open) {
      broughtFor.current = null;
      return;
    }
    if (!focusMachine || !bodyRef.current) return;
    const key = `${focusNode}|${focusModel}`;
    if (broughtFor.current === key) return;
    broughtFor.current = key;
    const card = bodyRef.current.querySelector<HTMLElement>(`#${CSS.escape(machineDomId(focusMachine))}`);
    const rows = card ? [...card.querySelectorAll<HTMLElement>("[data-model]")] : [];
    const row = focusModel ? rows.find((element) => sameModel(element.dataset.model ?? "", focusModel)) : undefined;
    bringIntoView(row ?? card?.querySelector<HTMLElement>("h3") ?? null);
  }, [open, focusMachine, focusNode, focusModel]);

  const jumpTo = (machine: Machine) =>
    bringIntoView(bodyRef.current?.querySelector<HTMLElement>(`#${CSS.escape(machineDomId(machine))} h3`) ?? null);

  const scaleGb = sharedScale(machines);
  const checking = machines.some((machine) => machine.hardware.state === "checking");

  return (
    <Sheet
      open={open}
      onClose={close}
      zIndex={zIndex}
      width="980px"
      title="Compare machines"
      headerExtra={
        <>
          <span className="mx-checked" aria-live="polite">
            {loading ? "Reading..." : data ? `Read ${formatTime(data.checkedAtUtc)}` : ""}
          </span>
          <Button size="sm" variant="ghost" icon="refresh" onClick={() => void refresh()} disabled={loading} title="Read the models and the hardware again">
            Refresh
          </Button>
        </>
      }
    >
      <SheetBody className="mx-body">
        <div ref={bodyRef} className="mx-content">
          {error && (
            <p className="mx-banner" role="alert">
              <Icon name="alert" size={15} />
              {error}
            </p>
          )}
          {!data && !error && <SkeletonCards />}
          {data && machines.length === 0 && <p className="mx-problem">No machines are configured.</p>}
          {machines.length > 0 && (
            <>
              <nav aria-label="Machines at a glance">
                <ul className="mx-overview">
                  {machines.map((machine) => (
                    <OverviewTile key={machine.id} machine={machine} scaleGb={scaleGb} onPick={() => jumpTo(machine)} />
                  ))}
                </ul>
              </nav>
              <Legend />
              {checking && <p className="sr-only" role="status">Some machines are still being read.</p>}
              <div className="mx-cards">
                {machines.map((machine) => (
                  <MachineCard
                    key={machine.id}
                    machine={machine}
                    focused={focusMachine?.id === machine.id}
                    focusModel={focusMachine?.id === machine.id ? focusModel : null}
                  />
                ))}
              </div>
            </>
          )}
        </div>
      </SheetBody>
    </Sheet>
  );
}
