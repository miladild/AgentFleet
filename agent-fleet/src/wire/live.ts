// The live view's shapes: one line of its log, cut down from the durable record in the live record modules, and one
// machine's status as the fleet status endpoint reports it (Api/StatusEndpoints.cs).

/** One line of the live view's log, cut down from an event of the durable record. */
export type LiveEvent = {
  id: number;
  at: string;
  step: number | null;
  kind: string;
  node: string | null;
  text: string;
  ok?: boolean;
  /** For a tool call: the tool, and the file, folder, search or command it was given. */
  tool?: string;
  target?: string;
};

/** Why a machine is down, as the background health check worked it out. */
export type NodeDiagnosis = { cause: string; detail: string; sinceUtc: string; lastAttemptUtc: string; lastAttempt: string };

/**
 * What a Junie Local machine's engine last said about its model (Api/StatusEndpoints.cs): the phase word and numbers only, never text
 * from the engine. "unknown" when its status does not say whether the model is loaded. The graphics memory is given only while the
 * model is loaded.
 */
export type EngineView = {
  activity: "unknown" | "unloaded" | "loading" | "idle" | "busy";
  /** How many requests the model is working on, and how many wait behind them; null when the status does not say. */
  running?: number | null;
  waiting?: number | null;
  /** Free and total graphics memory in MiB, while the model is loaded. */
  gpuFreeMiB?: number | null;
  gpuTotalMiB?: number | null;
  /** The context size the model is served with, in tokens. */
  contextLimit?: number | null;
  /** When the engine's status was read. */
  readAtUtc?: string;
};

/** One machine of the fleet, as the fleet status reports it: whether it is up and what it can do. */
export type LiveNode = {
  name: string;
  model: string;
  tier?: string | null;
  ready: boolean;
  reachable: boolean;
  listsModels?: boolean;
  answers?: boolean;
  reason?: string | null;
  /** Why the background check found the machine down, and what it last tried; null while it is up. */
  diagnosis?: NodeDiagnosis | null;
  /** What the machine's engine last said about its model; null for a machine that has no such state (any engine but Junie Local, or a status that could not be read). */
  engine?: EngineView | null;
  /** True when the fleet can start this machine's engine on its own computer (only Junie Local, installed beside its settings). */
  canStartEngine?: boolean;
  vision?: boolean;
  workspace?: boolean;
};

/** A machine's up/down status: the fields of a fleet machine that the machine card reads (see the wire module). */
export type NodeStatus = Pick<LiveNode, "name" | "ready" | "reachable" | "listsModels" | "answers" | "reason">;

/** The hub routing modes: "conservative" (day) keeps ordinary chat off the hub, "aggressive" (night) routes it there too. */
export type FleetMode = "conservative" | "aggressive";

export type FleetStatus = {
  mode: FleetMode;
  planMode: boolean;
  nodes: Pick<LiveNode, "name" | "model" | "ready" | "reachable" | "listsModels" | "answers" | "reason" | "diagnosis" | "engine" | "canStartEngine">[];
  recentActivity: { timestampUtc: string; node: string; reason: string }[];
};

export type LogTail = { file: string | null; lines: string[] };
