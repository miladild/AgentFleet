import type { FleetConfigNode } from "./configTypes";
import { ModelChips } from "./ModelChips";
import { PrepareComputer } from "./PrepareComputer";
import { AddMachineDetails, AddMachineDownload, MachineAddressRow, MachineError } from "./AddMachineParts";
import { useAddMachine } from "./useAddMachine";

export function AddMachine({ nodes, onAdd, saving }: { nodes: FleetConfigNode[]; onAdd: (node: FleetConfigNode) => Promise<boolean>; saving: boolean }) {
  const machine = useAddMachine(nodes, onAdd);
  const { address, url, connecting, models, error, model, setModel, role, setRole, name, setName, wanted, setWanted } = machine;

  return (
    <div className="border border-neutral-700 rounded-md p-3 space-y-2">
      <h4 className="text-xs text-neutral-300">Add a machine</h4>
      <p className="text-[11px] text-neutral-500">
        Any computer on your network running Ollama. Type its address: an IP or name is enough, the port and /v1 are added.
      </p>
      <MachineAddressRow address={address} url={url} connecting={connecting} onChange={machine.changeAddress} onConnect={machine.connect} />

      {models && (
        <div className="space-y-2">
          <p className="text-[11px] text-emerald-400">
            Connected. {models.length > 0 ? "Pick the model this machine should serve, or download another:" : "It has no models yet. Download one onto it:"}
          </p>
          {models.length > 0 && <ModelChips models={models} current={model} onPick={setModel} />}
          <AddMachineDownload wanted={wanted} setWanted={setWanted} url={url} onDone={machine.downloaded} />
          <AddMachineDetails
            name={name}
            setName={setName}
            role={role}
            setRole={setRole}
            saving={saving}
            canAdd={!!model}
            onAdd={machine.add}
          />
        </div>
      )}
      {error && <MachineError error={error} unreached={models === null} />}
      <PrepareComputer />
    </div>
  );
}
