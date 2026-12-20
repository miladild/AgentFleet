"use client";

import type { InstalledModel, MachineHardware } from "@/wire/machines";
import { Icon, type IconName } from "../ui/icons";
import { cx } from "../ui/cx";
import { FIT_HINTS, FIT_LABELS, fitOf, formatGb, modelBar, sizeGb, type FitState } from "./machinesModel";

const FIT_ICONS: Record<FitState, IconName> = {
  fits: "check",
  tight: "alert",
  spills: "alert",
  "too-big": "crossCircle",
  unknown: "help",
};

/** The fit in words with its icon: the colour beside it is never the only sign. */
export function FitTag({ fit, className }: { fit: FitState; className?: string }) {
  return (
    <span className={cx("mx-fit", `mx-fit-${fit}`, className)} title={FIT_HINTS[fit]}>
      <Icon name={FIT_ICONS[fit]} size={13} />
      {FIT_LABELS[fit]}
    </span>
  );
}

/**
 * The track a model's bar runs on: the VRAM zone, the RAM zone after it, and the model's size drawn over both. The part past
 * the VRAM line is hatched, because that part would run from main memory.
 */
export function ModelBar({ sizeBytes, hardware, scaleGb, fit }: { sizeBytes: number; hardware: MachineHardware; scaleGb: number; fit: FitState }) {
  const bar = modelBar(sizeBytes, hardware, scaleGb);
  const size = formatGb(sizeGb(sizeBytes));
  const title = hardware.state === "known"
    ? `${size} model; ${formatGb(hardware.vramGb)} VRAM, ${formatGb(hardware.ramGb)} RAM`
    : `${size} model`;
  return (
    <div className={cx("mx-bar", `mx-bar-${fit}`)} title={title} aria-hidden="true">
      {bar.vramLinePct !== null && <span className="mx-zone mx-zone-vram" style={{ width: `${bar.vramLinePct}%` }} />}
      {bar.vramLinePct !== null && bar.ramEndPct !== null && (
        <span className="mx-zone mx-zone-ram" style={{ left: `${bar.vramLinePct}%`, width: `${bar.ramEndPct - bar.vramLinePct}%` }} />
      )}
      {bar.inVramPct > 0 && <span className="mx-fill mx-fill-vram" style={{ width: `${bar.inVramPct}%` }} />}
      {bar.inRamPct > 0 && <span className="mx-fill mx-fill-ram" style={{ left: `${bar.inVramPct}%`, width: `${bar.inRamPct}%` }} />}
      {bar.vramLinePct !== null && bar.vramLinePct < 100 && <span className="mx-line" style={{ left: `${bar.vramLinePct}%` }} />}
      {bar.overflow && <span className="mx-overflow" />}
    </div>
  );
}

/** One installed model: its name, size and details, whether the fleet uses it, and its bar against the machine's memory. */
export function ModelBarRow({
  model,
  hardware,
  scaleGb,
  focused,
}: {
  model: InstalledModel;
  hardware: MachineHardware;
  scaleGb: number;
  focused: boolean;
}) {
  const fit = fitOf(model.sizeBytes, hardware);
  const used = model.usedBy.length > 0;
  const details = [model.parameterSize, model.quantization].filter(Boolean).join(" · ");
  return (
    <li className={cx("mx-model", used && "mx-model-used")} data-model={model.name} data-focused={focused || undefined} tabIndex={-1}>
      <div className="mx-model-head">
        <span className="mx-model-name" title={model.name}>{model.name}</span>
        {used && (
          <span className="mx-uses">
            <Icon name="check" size={12} />
            Fleet uses: {model.usedBy.join(", ")}
          </span>
        )}
        <span className="mx-model-size">{formatGb(sizeGb(model.sizeBytes))}</span>
      </div>
      <div className="mx-model-body">
        <ModelBar sizeBytes={model.sizeBytes} hardware={hardware} scaleGb={scaleGb} fit={fit} />
        <FitTag fit={fit} />
      </div>
      {details && <div className="mx-model-meta">{details}</div>}
      <span className="sr-only">{FIT_HINTS[fit]}</span>
    </li>
  );
}
