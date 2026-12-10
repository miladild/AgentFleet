import type { McpServerConfig } from "@/wire/tools";
import type { ApprovalLevel } from "@/wire/approval";
import type { McpStatus, ToolConfig } from "@/wire/tools";
import type { CommandToolConfig, CommandToolStatus } from "@/wire/tools";
import type { WeeklyProbeConfig } from "@/wire/setup";
import type { LiveNode } from "@/wire/live";

/** The sections of the config dialog, one per tab. */
export type Tab = "setup" | "machines" | "tools" | "sandbox" | "routing" | "history" | "limits" | "models" | "appearance";
