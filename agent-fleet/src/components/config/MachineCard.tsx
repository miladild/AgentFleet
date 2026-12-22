import { useState } from "react";
import { FitProbe } from "../models/FitProbe";
import { EngineField } from "./EngineField";
import type { FeedbackCount, FleetConfigNode } from "@/wire/config";
import type { NodeStatus } from "@/wire/live";
import { EditToggle, FallbackToggle, FeedbackBadge, MachineNameFields, MachineStatusDot, RemoveMachineButton } from "./MachineCardControls";
import type { AttemptLimitInfo } from "./MachineAttemptField";
import { MachineSettings } from "./MachineSettings";
import { MachineStatusNote } from "./MachineStatusNote";
import { useModelCheck } from "./useModelCheck";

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
  attemptLimit,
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
  attemptLimit: AttemptLimitInfo;
  fallbackNodeName: string | null;
  onContextSaved: (nodeName: string, contextLength: number, version: string) => void;
  onReload: () => void;
}) {
  const modelCheck = useModelCheck(node.url, node.api);
  const [open, setOpen] = useState(false);
  const [fitOpen, setFitOpen] = useState(false);
  const [fitMeasureSignal, setFitMeasureSignal] = useState(0);

  return (
    <div className="cfg-machine bg-neutral-800/60 border border-neutral-700 rounded-md p-3 space-y-2">
      <div className="flex items-center gap-2">
        <MachineStatusDot status={status} />
        <MachineNameFields node={node} onChange={onChange} />
        <FeedbackBadge feedback={feedback} />
        <FallbackToggle node={node} onMakeFallback={onMakeFallback} />
        <EditToggle open={open} onToggle={() => setOpen((v) => !v)} />
        <RemoveMachineButton node={node} canRemove={canRemove} onRemove={onRemove} />
      </div>
      <EngineField node={node} onChange={onChange} />
      <MachineStatusNote status={status} model={node.model} url={node.url} api={node.api} />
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
        <MachineSettings
          node={node}
          index={index}
          defaultContextLength={defaultContextLength}
          attemptLimit={attemptLimit}
          onChange={onChange}
          onMeasure={() => {
            setFitOpen(true);
            setFitMeasureSignal((current) => current + 1);
          }}
          modelCheck={modelCheck}
        />
      )}
    </div>
  );
}
