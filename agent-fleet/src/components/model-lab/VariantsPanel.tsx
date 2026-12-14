"use client";

import { useMemo, useState } from "react";
import type { ModelLabBase, ModelLabMachine, ModelLabVariant } from "@/wire/modelLab";
import { Button } from "../ui/Button";
import { Pill } from "../ui/Badge";
import { SettingsEditor } from "./SettingsEditor";
import { VariantList } from "./VariantList";
import { buildCreateRequest, buildRows, fullVariantName, hasProblem, toolsBadge, variantNameProblem } from "./modelLabModel";
import { createVariant, deleteVariant, listMachines, listModels, listVariants, readBase, type LabResult } from "./modelLabApi";
import { useLoad, type Load } from "./useLoad";

/** Makes a variant of an installed model and lists the variants. Each step starts from the one before it. */
export function VariantsPanel() {
  const machines = useLoad<ModelLabMachine[], null>(null, () => listMachines());
  const [pickedNode, setPickedNode] = useState("");
  const machineList = machines.load.status === "ready" ? machines.load.data : [];
  // The first machine is the one shown until the user picks another.
  const node = machineList.some((machine) => machine.node === pickedNode) ? pickedNode : machineList[0]?.node ?? "";

  const models = useLoad<string[], string>(node, (key) => (key ? listModels(key) : emptyList()));
  const [pickedModel, setPickedModel] = useState("");
  const modelList = models.load.status === "ready" ? models.load.data : [];
  const model = modelList.includes(pickedModel) ? pickedModel : modelList[0] ?? "";

  const base = useLoad<ModelLabBase | null, string>(JSON.stringify([node, model]), (key) => {
    const [machine, name] = JSON.parse(key) as [string, string];
    return machine && name ? readBase(machine, name) : Promise.resolve<LabResult<ModelLabBase | null>>({ ok: true, data: null });
  });
  const variants = useLoad<ModelLabVariant[], null>(null, () => listVariants());

  const [inputs, setInputs] = useState<Record<string, string>>({});
  const [name, setName] = useState("");
  const [creating, setCreating] = useState(false);
  const [createError, setCreateError] = useState<string | null>(null);
  const [created, setCreated] = useState<string | null>(null);

  const baseData = base.load.status === "ready" ? base.load.data : null;
  const tools = toolsBadge(baseData?.capabilities.includes("tools") ?? false);
  const rows = useMemo(() => (baseData ? buildRows(baseData, inputs) : []), [baseData, inputs]);
  const nameProblem = name.trim() === "" ? null : variantNameProblem(name);
  const request = baseData ? buildCreateRequest({ node, baseModel: model, name, rows }) : null;
  const canCreate = request !== null && !creating;

  const pickNode = (value: string) => {
    setPickedNode(value);
    setPickedModel("");
    setInputs({});
    setCreateError(null);
    setCreated(null);
  };
  const pickModel = (value: string) => {
    setPickedModel(value);
    setInputs({});
    setCreateError(null);
    setCreated(null);
  };
  const changeInput = (settingName: string, text: string) => {
    setInputs((current) => ({ ...current, [settingName]: text }));
    setCreateError(null);
    setCreated(null);
  };

  const create = async () => {
    if (!request) return;
    setCreating(true);
    setCreateError(null);
    setCreated(null);
    const result = await createVariant(request);
    setCreating(false);
    if (!result.ok) {
      setCreateError(result.message);
      return;
    }
    setCreated(result.data.name);
    setName("");
    setInputs({});
    variants.retry();
  };

  const remove = async (id: string) => {
    const result = await deleteVariant(id);
    if (result.ok) variants.retry();
    return result;
  };

  return (
    <div className="ml-panel">
      <section className="ml-make" aria-labelledby="ml-make-title">
        <h2 id="ml-make-title" className="ml-h2">
          Make a variant
        </h2>
        <p className="ml-note">A variant is a copy of an installed model with some settings changed. The copy is stored on the machine.</p>

        <MachineAndModel
          machines={machines.load}
          models={models.load}
          node={node}
          model={model}
          onNode={pickNode}
          onModel={pickModel}
          onRetryMachines={machines.retry}
          onRetryModels={models.retry}
        />

        {base.load.status === "loading" && model && <p className="ml-note">Reading the model's settings...</p>}
        {base.load.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not read this model. {base.load.message}</p>
            <Button size="sm" onClick={base.retry}>
              Try again
            </Button>
          </div>
        )}

        {baseData && (
          <>
            <div className="ml-base-head">
              <span className="ml-base-title">{baseData.model}</span>
              <Pill tone={tools.tone}>{tools.text}</Pill>
            </div>
            <p className="ml-note">Change only what you need. Settings marked “No effect on plan runs” are kept, but plan runs do not use them.</p>
            <SettingsEditor rows={rows} onInput={changeInput} />

            <div className="ml-name">
              <label className="ml-label" htmlFor="ml-variant-name">
                Variant name
              </label>
              <div className="ml-name-row">
                <span className="ml-name-prefix" aria-hidden="true">
                  lab-
                </span>
                <input
                  id="ml-variant-name"
                  className="ui-input"
                  value={name}
                  placeholder="my-tuned-model"
                  aria-invalid={nameProblem !== null || undefined}
                  aria-describedby="ml-variant-name-help"
                  onChange={(event) => setName(event.target.value)}
                />
              </div>
              <p id="ml-variant-name-help" className={nameProblem ? "ml-setting-message ml-setting-error" : "ml-setting-message"}>
                {nameProblem ?? (name.trim() ? `Saved as ${fullVariantName(name)}.` : "Names start with lab- and use lowercase letters, digits, dots, hyphens or underscores.")}
              </p>
            </div>

            <div className="ml-actions">
              <Button variant="primary" disabled={!canCreate} onClick={create}>
                {creating ? "Creating..." : "Create variant"}
              </Button>
              {!canCreate && !creating && <span className="ml-note">{hasProblem(rows) ? "Fix the highlighted setting first." : "Enter a name to create it."}</span>}
            </div>
            {createError && (
              <p className="ml-notice ml-notice-error" role="alert">
                {createError}
              </p>
            )}
            {created && (
              <p className="ml-notice ml-notice-ok" role="status">
                Created {created} on {node}.
              </p>
            )}
          </>
        )}
      </section>

      <section className="ml-list" aria-labelledby="ml-list-title">
        <h2 id="ml-list-title" className="ml-h2">
          Variants
        </h2>
        <VariantList load={variants.load} onRetry={variants.retry} onDelete={remove} />
      </section>
    </div>
  );
}

/** The machine and model choosers, each with its own loading, empty and error states. */
function MachineAndModel({
  machines,
  models,
  node,
  model,
  onNode,
  onModel,
  onRetryMachines,
  onRetryModels,
}: {
  machines: Load<ModelLabMachine[]>;
  models: Load<string[]>;
  node: string;
  model: string;
  onNode: (value: string) => void;
  onModel: (value: string) => void;
  onRetryMachines: () => void;
  onRetryModels: () => void;
}) {
  if (machines.status === "loading") return <p className="ml-note">Loading machines...</p>;
  if (machines.status === "error") {
    return (
      <div className="ml-notice ml-notice-error" role="alert">
        <p>Could not load the machines. {machines.message}</p>
        <Button size="sm" onClick={onRetryMachines}>
          Try again
        </Button>
      </div>
    );
  }
  if (machines.data.length === 0) {
    return <p className="ml-note">No text machine is set up yet. Add one in Machine settings first.</p>;
  }
  return (
    <div className="ml-choosers">
      <div className="ml-field">
        <label className="ml-label" htmlFor="ml-machine">
          Machine
        </label>
        <select id="ml-machine" className="ui-input" value={node} onChange={(event) => onNode(event.target.value)}>
          {machines.data.map((machine) => (
            <option key={machine.node} value={machine.node}>
              {machine.node}
            </option>
          ))}
        </select>
      </div>
      <div className="ml-field">
        <label className="ml-label" htmlFor="ml-model">
          Installed model
        </label>
        {models.status === "loading" && <p className="ml-note">Loading models...</p>}
        {models.status === "error" && (
          <div className="ml-notice ml-notice-error" role="alert">
            <p>Could not load the models. {models.message}</p>
            <Button size="sm" onClick={onRetryModels}>
              Try again
            </Button>
          </div>
        )}
        {models.status === "ready" && models.data.length === 0 && <p className="ml-note">This machine has no models installed.</p>}
        {models.status === "ready" && models.data.length > 0 && (
          <select id="ml-model" className="ui-input" value={model} onChange={(event) => onModel(event.target.value)}>
            {models.data.map((entry) => (
              <option key={entry} value={entry}>
                {entry}
              </option>
            ))}
          </select>
        )}
      </div>
    </div>
  );
}

/** A read that has nothing to read: no machine chosen yet. */
function emptyList(): Promise<LabResult<string[]>> {
  return Promise.resolve({ ok: true, data: [] });
}
