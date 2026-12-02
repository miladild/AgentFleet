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
  vision?: boolean;
  workspace?: boolean;
};
