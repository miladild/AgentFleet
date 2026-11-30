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

// How long a backend call may wait for its answer before it gives up. Quick calls use the first; a plan report, and
// starting, stopping, approving or rejecting a plan, use the second. A busy hub can be slow to build a report, and a
// short limit on an action could leave the user unsure whether it happened.
export const QUICK_TIMEOUT_MS = 15000;
export const LONG_TIMEOUT_MS = 60000;

// What a backend call ends with when the backend does not answer in time.
export class BackendTimeoutError extends Error {
  constructor(timeoutMs: number) {
    super(`Fleet backend did not answer within ${Math.round(timeoutMs / 1000)} seconds.`);
    this.name = "TimeoutError";
  }
}

// fetch with a limit on how long the answer may take: the headers must arrive within timeoutMs (the caller reads the
// body after that). The caller's own signal still ends the call at once, with its own reason. The two signals are
// joined by hand, so this does not depend on AbortSignal.any or AbortSignal.timeout.
export async function backendFetch(url: string, init: RequestInit = {}, timeoutMs = QUICK_TIMEOUT_MS): Promise<Response> {
  const controller = new AbortController();
  const caller = init.signal;
  const stopWithCaller = () => controller.abort(caller?.reason);
  const timer = setTimeout(() => controller.abort(new BackendTimeoutError(timeoutMs)), timeoutMs);
  if (caller?.aborted) controller.abort(caller.reason);
  else caller?.addEventListener("abort", stopWithCaller, { once: true });
  try {
    return await fetch(url, { ...init, signal: controller.signal });
  } catch (error) {
    throw controller.signal.reason instanceof BackendTimeoutError ? controller.signal.reason : error;
  } finally {
    clearTimeout(timer);
    caller?.removeEventListener("abort", stopWithCaller);
  }
}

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
