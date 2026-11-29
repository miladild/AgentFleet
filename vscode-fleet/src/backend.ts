import * as vscode from "vscode";
import {
webUiBase
} from "./fleetLink";

// Talks directly to the .NET AG-UI backend - no CopilotKit, no Next.js proxy,
// no Copilot model or tokens involved at any point. The address is the
// "agentFleet.backendUrl" setting (default http://localhost:8000, which is right
// when VS Code runs on the same machine as the backend); point it at the hub's
// address to use @fleet from another machine on the network.
const DEFAULT_BACKEND = "http://localhost:8000";

export function backendBase(): string {
  const configured = vscode.workspace.getConfiguration("agentFleet").get<string>("backendUrl", DEFAULT_BACKEND);
  return (configured || DEFAULT_BACKEND).trim().replace(/\/+$/, "");
}

export const backendUrl = () => `${backendBase()}/`;

export const sessionsUrl = () => `${backendBase()}/api/sessions`;

export const plansUrl = () => `${backendBase()}/api/plans`;

export const approvalsUrl = () => `${backendBase()}/api/approvals`;

export const fleetToolsUrl = () => `${backendBase()}/api/fleet-tools`;

// The web UI, for the live view of a plan (see webUiBase).
export const webBase = () => webUiBase(backendBase(), vscode.workspace.getConfiguration("agentFleet").get<string>("webUrl", ""));

// The hub's tools read files by path on the hub. When VS Code runs on that same machine, the paths
// VS Code shows are valid for them; from another machine they are not, and only the content helps.
export function backendIsOnThisMachine(): boolean {
  try {
    const host = new URL(backendBase()).hostname.replace(/^\[|\]$/g, "").toLowerCase();
    return host === "localhost" || host === "127.0.0.1" || host === "::1";
  } catch {
    return false;
  }
}
