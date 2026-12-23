// The machines view (GET /api/machines): every Ollama server of the fleet with its graphics cards, memory and installed
// models. Config entries that share one server are one machine. Nothing in it names an address, an account or a key.

/** "known": read; "checking": a reading is running; "unknown": no way to read it; "failed": a reading did not work. */
export type HardwareState = "known" | "checking" | "unknown" | "failed";

export type GpuCard = { name: string; vramGb: number };

export type MachineHardware = {
  state: HardwareState;
  /** "this-computer" or "ssh"; null when nothing was read. */
  source: string | null;
  os: string | null;
  gpus: GpuCard[];
  /** Every card added together; 0 when the machine was read and has none; null unless known. */
  vramGb: number | null;
  ramGb: number | null;
  /** Why something is missing, in words. */
  reason: string | null;
  checkedAtUtc: string | null;
};

export type MachineNode = {
  name: string;
  model: string;
  tier: string | null;
  vision: boolean;
  fallback: boolean;
  turnedOff: boolean;
};

export type InstalledModel = {
  name: string;
  sizeBytes: number;
  parameterSize: string | null;
  quantization: string | null;
  family: string | null;
  /** The config entries on this machine that are set to use it. */
  usedBy: string[];
};

export type Machine = {
  /** The name of its first config entry. */
  id: string;
  nodes: MachineNode[];
  thisComputer: boolean;
  api: "ollama" | "openai" | "magnitude" | "junie" | "strata";
  turnedOff: boolean;
  /** Null when it was not asked (turned off, or an OpenAI-compatible server). */
  reachable: boolean | null;
  modelsProblem: string | null;
  /** Largest first; null when they could not be read. */
  models: InstalledModel[] | null;
  /** Config entries whose model the machine does not have. */
  missing: { node: string; model: string }[];
  hardware: MachineHardware;
};

export type MachineInventory = { checkedAtUtc: string; machines: Machine[] };
