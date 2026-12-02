import * as vscode from "vscode";
import { isLoopbackUrl, webUiBase } from "./fleetLink";
import { isObject } from "./guards";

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

/**
 * Calls the backend with backendFetch and reads its JSON body. A failed status is returned without reading the body,
 * and the data is typed unknown so each caller checks what it receives and decides what a failure means.
 */
export async function backendJson(
  url: string,
  init?: RequestInit,
  timeoutMs?: number,
): Promise<{ ok: true; data: unknown } | { ok: false; status: number }> {
  const response = await backendFetch(url, init, timeoutMs);
  if (!response.ok) return { ok: false, status: response.status };
  return { ok: true, data: await response.json() };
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
  return isLoopbackUrl(backendBase());
}

// The body of a streamed reply (server-sent events), and its reader.
export type ReplyBody = NonNullable<Response["body"]>;
export type ReplyReader = ReadableStreamDefaultReader<Uint8Array>;

// Posts a request to the AG-UI endpoint. No time limit here: a turn can wait many minutes for a model, so the caller
// decides whether a limit applies (see backendFetch).
export function postToFleet(body: unknown, signal?: AbortSignal): Promise<Response> {
  return fetch(backendUrl(), {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: JSON.stringify(body),
    signal,
  });
}

// The JSON of one server-sent "data:" line, or undefined when the line carries no event: a line of another kind, an
// empty or "[DONE]" payload, JSON that does not parse (a partial chunk; the next one carries on), or JSON that is not an
// object (a number, a string or a boolean, which the event readers ignore anyway). A JSON null is not skipped: it has
// always failed the read with a TypeError, and both readers rely on that failure to end the reply with an error.
export function parseSseEvent(line: string): Record<string, unknown> | undefined {
  if (!line.startsWith("data:")) return undefined;
  const payload = line.slice(5).trim();
  if (!payload || payload === "[DONE]") return undefined;
  let parsed: unknown;
  try {
    parsed = JSON.parse(payload);
  } catch {
    return undefined;
  }
  if (parsed === null) throw new TypeError("Cannot read properties of null (reading 'type')");
  return isObject(parsed) ? parsed : undefined;
}

// The text of a failed answer, trimmed; empty when its body cannot be read.
export async function failureDetails(response: Response): Promise<string> {
  return (await response.text().catch(() => "")).trim();
}
