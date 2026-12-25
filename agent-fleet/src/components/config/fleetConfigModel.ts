import type { Notice } from "@/components/shared/messages";
import { nodesForSave } from "../shared/visionPresentation";
import type { FleetConfigData } from "@/wire/config";

/** A config-page status line; `reload` asks the page to re-read the saved configuration. */
export type FleetMessage = Notice & { reload?: boolean };

/** What the draft looks like when it matches the saved configuration; comparing two snapshots tells whether anything changed. */
export const snapshot = (data: FleetConfigData) =>
  JSON.stringify({
    nodes: data.nodes,
    triageModel: data.triageModel,
    limits: data.limits ?? null,
    testWriter: data.plan?.testWriterNode ?? null,
    heavyStepsOnHub: data.plan?.heavyStepsOnHub ?? false,
  });

/** The body of a save. The tool switches go as plain on and off flags. */
export function toSavePayload(next: FleetConfigData) {
  return {
    triageModel: next.triageModel,
    ifVersion: next.version,
    nodes: nodesForSave(next.nodes),
    tools: Object.fromEntries(Object.entries(next.tools).map(([name, tool]) => [name, tool.enabled])),
    mcpServers: next.mcpServers,
    // Left out when unknown, so the backend keeps what it has.
    customTools: next.customTools,
    // The whole limits block; left out when unknown, so the backend keeps what it has.
    limits: next.limits,
    // The whole plan block; testWriterNode null means the automatic writer. Left out when unknown, so the backend keeps what it has.
    plan: next.plan ?? undefined,
  };
}

/** The configuration the backend answered a save with, in the shape the draft keeps. */
export function configFromSaveResponse(data: FleetConfigData): FleetConfigData {
  return {
    version: data.version,
    defaultContextLength: data.defaultContextLength,
    triageModel: data.triageModel,
    nodes: data.nodes,
    tools: data.tools,
    mcpServers: data.mcpServers,
    mcpStatus: data.mcpStatus,
    history: data.history,
    chatApprovals: data.chatApprovals,
    weeklyProbe: data.weeklyProbe,
    customTools: data.customTools,
    customStatus: data.customStatus,
    limits: data.limits,
    limitsInEffect: data.limitsInEffect,
    limitRanges: data.limitRanges,
    plan: data.plan,
    testWriter: data.testWriter,
  };
}
