import type { ApprovalLevel } from "./approval";
import type { CommandToolConfig, CommandToolStatus, McpServerConfig, McpStatus, ToolConfig } from "./tools";
import type { WeeklyProbeConfig } from "./setup";

/** One machine in the fleet configuration, as the config page reads it and saves it back. */
export type FleetConfigNode = {
  name: string;
  url: string;
  model: string;
  purpose: string;
  tier: string | null;
  vision: boolean;
  fallback: boolean;
  /** The most tokens of context this machine is asked for; null means the fleet's default. */
  contextLength?: number | null;
  api?: string | null;
  caveman?: string | null;
  ponytail?: string | null;
  /** off (default): a model that thinks first is told not to; model: the model's own behaviour. */
  thinking?: string | null;
  /** For a vision machine only: off, ondemand or always. Absent means on demand. */
  visionMode?: string | null;
  workspace?: WorkerWorkspaceConfig | null;
  clearWorkspace?: boolean;
  /** How the Setup tab may update Ollama on this machine. Edited in fleet.config.json; carried through a save unchanged. */
  ollamaUpdate?: { method?: string | null; host?: string | null; port?: number; user?: string | null; keyPath?: string | null; hostKey?: string | null } | null;
  /**
   * The longest one plan-step attempt whose model runs on this machine may take, in minutes (5 to 240). Null or absent means
   * the fleet-wide limit (limits.attemptMinutes). Sent back as held: null clears it.
   */
  attemptMinutes?: number | null;
};

/** The names of the fleet-wide plan-run limits, as the limits block of the configuration spells them. */
export type PlanLimitName = "attemptMinutes" | "stepMinutes" | "runHours" | "toolCallsPerRound" | "roundsPerStage" | "attemptsPerStep" | "modelWaitMinutes";

/**
 * The fleet-wide plan-run limits as saved: each one in its unit (minutes, hours or a count). Null or absent means the
 * environment variable when one is set, else the built-in default. A save sends the whole block: a key left out or null goes
 * back to that fallback. Leaving the block out of a save keeps it as it is.
 */
export type FleetLimitsConfig = Partial<Record<PlanLimitName, number | null>>;

/** Where a limit in effect comes from: the machine's own setting, the limits block, the environment variable, or the default. */
export type PlanLimitSource = "machine" | "fleet" | "environment" | "default";

/** One limit in effect, with its source. */
export type PlanLimitInEffect = { value: number; source: PlanLimitSource };

/** The allowed range of one limit, its built-in default, its environment variable and what applies when the limits block leaves it out. */
export type PlanLimitRange = {
  min: number;
  max: number;
  default: number;
  /** A plain-words unit for labels and messages: minutes, hours, tool-call rounds, rounds or attempts. */
  unit: string;
  /** The environment variable that sets it when the limits block does not, or null when there is none. */
  environmentKey: string | null;
  /** The value that applies when the limits block leaves it out: the environment's (source environment) or the default. */
  fallback: PlanLimitInEffect;
};

/**
 * Plan settings as saved. testWriterNode says who writes the tests step of a tests-first plan: "auto", "step" or the name of a
 * configured non-vision node. Null or absent means the built-in default (testWriter.default). heavyStepsOnHub lets the hub's model
 * write heavy steps in Conservative mode; absent means off.
 */
export type FleetPlanConfig = { testWriterNode?: string | null; heavyStepsOnHub?: boolean };

/** Where the test writer in effect comes from: plan.testWriterNode, or the built-in default when it is not set. */
export type TestWriterSource = "setting" | "default";

/** The test writer of a tests-first plan as a config read or save reports it. */
export type TestWriterInfo = {
  /** plan.testWriterNode as saved, or null when it is not set. */
  setting: string | null;
  /** The built-in default used when the setting is not there ("auto" unless changed in code). */
  default: string;
  /** The choice in effect now ("auto", "step" or a node name) and its source. */
  inEffect: { value: string; source: TestWriterSource };
  /**
   * What the automatic choice picks now: the hub, the heavy-tier node used when the hub is not allowed (null when there is
   * none, and then the step's own machine writes), and whether the hub mode allows the hub (a plan's recovery scope can still
   * turn it away).
   */
  automatic: { hub: string | null; heavyNode: string | null; hubAllowed: boolean };
};

export type WorkerWorkspaceConfig = {
  host: string;
  user: string;
  keyPath: string;
  hostKey: string;
  root: string;
  platform: "linux" | "windows" | "";
  port: number;
};

/** The whole fleet configuration that the config page loads, edits and saves. */
export type FleetConfigData = {
  version: string;
  defaultContextLength: number;
  triageModel: string;
  nodes: FleetConfigNode[];
  tools: Record<string, ToolConfig>;
  mcpServers: Record<string, McpServerConfig>;
  mcpStatus: McpStatus[];
  history?: { deleteAfterDays: number };
  chatApprovals?: { mode: ApprovalLevel; enabled: boolean; timeoutSeconds: number };
  weeklyProbe?: WeeklyProbeConfig;
  customTools?: Record<string, CommandToolConfig>;
  customStatus?: CommandToolStatus[];
  /** The fleet-wide plan-run limits as saved; every key is present, null when the limits block does not set it. */
  limits?: Record<PlanLimitName, number | null>;
  /** Each limit's value in effect now, with its source (fleet, environment or default). */
  limitsInEffect?: Record<PlanLimitName, PlanLimitInEffect>;
  /** Each limit's range, default and fallback. */
  limitRanges?: Record<PlanLimitName, PlanLimitRange>;
  /** Plan settings as saved; sent back whole on save, and testWriterNode null means the automatic writer. */
  plan?: FleetPlanConfig | null;
  /** The test writer in effect and what the automatic choice picks now. */
  testWriter?: TestWriterInfo;
};

/** The body of a configuration save that changes only the plan-run limits. */
export type FleetLimitsSaveRequest = { limits: FleetLimitsConfig; ifVersion?: string };

/** Thumbs up and down counts that the chat has recorded for one machine's answers. */
export type FeedbackCount = { node: string; up: number; down: number };

/** A model name and its size, as a machine reports them in its model list. */
export type FetchedModel = { name: string; sizeBytes: number };

/** What turning off one engine did: gave its memory back, had nothing loaded, was left on on purpose, or could not be turned off. */
export type EngineTurnOffOutcome = "turnedOff" | "nothing" | "skipped" | "failed";

/** One engine a machine switch left unused, with what was done about it in one sentence. */
export type EngineTurnOffItem = { engine: string; outcome: EngineTurnOffOutcome; message: string };

/**
 * The turn-off of unused engines that a save which switched a machine to another engine started. A save answers with it while it
 * is still running; GET /api/fleet-config/engine-turn-off answers `{ report }` with the latest one, done or not.
 */
export type EngineTurnOffReport = { id: number; state: "running" | "done"; items: EngineTurnOffItem[] };
