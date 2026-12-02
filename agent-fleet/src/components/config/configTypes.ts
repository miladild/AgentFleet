import type { McpServerConfig } from "../tools/mcpCatalog";
import { type ApprovalLevel } from "../approvals/approvalPresentation";
import { type McpStatus,type ToolConfig } from "../tools/toolsForm";
import type { CommandToolConfig,CommandToolStatus } from "../tools/commandToolModel";
import type { WeeklyProbeConfig } from "../setup/weeklyPresentation";
import type { LiveNode } from "@/wire/live";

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
};

type WorkerWorkspaceConfig = {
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
};

/** A machine's up/down status: the fields of a fleet machine that the machine card reads (see the wire module). */
export type NodeStatus = Pick<LiveNode, "name" | "ready" | "reachable" | "listsModels" | "answers" | "reason">;

/** Thumbs up and down counts that the chat has recorded for one machine's answers. */
export type FeedbackCount = { node: string; up: number; down: number };

/** A model name and its size, as a machine reports them in its model list. */
export type FetchedModel = { name: string; sizeBytes: number };

/** The sections of the config dialog, one per tab. */
export type Tab = "setup" | "machines" | "tools" | "sandbox" | "routing" | "history" | "models";
