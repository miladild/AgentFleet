"use client";

import { useState } from "react";
import type { ModelLabVariant } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { Pill } from "../ui/Badge";
import { describeParameters, toolsBadge } from "./modelLabModel";
import type { LabResult } from "./modelLabApi";
import type { Load } from "./useLoad";

/** The variants the lab has made, each with its changed settings, a tools indicator and a delete with a confirm step. */
export function VariantList({
  load,
  onRetry,
  onDelete,
}: {
  load: Load<ModelLabVariant[]>;
  onRetry: () => void;
  onDelete: (id: string) => Promise<LabResult<void>>;
}) {
  const [confirming, setConfirming] = useState<string | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const [deleteError, setDeleteError] = useState<string | null>(null);
  const [removed, setRemoved] = useState<string[]>([]);

  if (load.status === "loading") return <p className="ml-note">Loading variants...</p>;
  if (load.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the variants. {load.message}</p>
        <Button size="sm" onClick={onRetry}>
          Try again
        </Button>
      </div>
    );
  }

  const variants = load.data.filter((variant) => !removed.includes(variant.id));
  if (variants.length === 0) {
    return <p className="ml-note">No variants yet. Pick an installed model on the left and make one.</p>;
  }

  const remove = async (variant: ModelLabVariant) => {
    setDeleting(variant.id);
    setDeleteError(null);
    const result = await onDelete(variant.id);
    setDeleting(null);
    setConfirming(null);
    if (result.ok) setRemoved((ids) => [...ids, variant.id]);
    else setDeleteError(`Could not delete ${variant.name}. ${result.message}`);
  };

  return (
    <div className="ml-variants">
      {deleteError && (
        <p className="ml-notice ml-notice-error" role="alert">
          {deleteError}
        </p>
      )}
      <ul className="ml-variant-list" aria-label="Variants">
        {variants.map((variant) => {
          const tools = toolsBadge(variant.toolsSupported);
          const changes = describeParameters(variant.parameters);
          const isConfirming = confirming === variant.id;
          return (
            <li key={variant.id} className="ml-variant">
              <div className="ml-variant-head">
                <code className="ml-variant-name">{variant.name}</code>
                <Pill tone={tools.tone}>{tools.text}</Pill>
              </div>
              <p className="ml-variant-from">
                From {variant.baseModel} on {variant.node}
                {variant.createdUtc && ` · ${new Date(variant.createdUtc).toLocaleDateString()}`}
              </p>
              <p className="ml-variant-changes">
                {changes.length === 0 && variant.system === null ? "No settings changed." : changes.join(" · ")}
                {variant.system !== null && (changes.length > 0 ? " · system prompt set" : "System prompt set.")}
              </p>
              {isConfirming ? (
                <div className="ml-confirm" role="group" aria-label={`Confirm delete of ${variant.name}`}>
                  <p>Delete {variant.name} from {variant.node}? Its model is removed from the machine.</p>
                  <div className="ml-actions">
                    <Button size="sm" variant="danger" disabled={deleting === variant.id} onClick={() => remove(variant)}>
                      {deleting === variant.id ? "Deleting..." : "Delete"}
                    </Button>
                    <Button size="sm" variant="ghost" disabled={deleting === variant.id} onClick={() => setConfirming(null)}>
                      Cancel
                    </Button>
                  </div>
                </div>
              ) : (
                <div className="ml-actions">
                  <Button size="sm" variant="ghost" icon="trash" aria-label={`Delete ${variant.name}`} onClick={() => setConfirming(variant.id)}>
                    Delete
                  </Button>
                </div>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}
