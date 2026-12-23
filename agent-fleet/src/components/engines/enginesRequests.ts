import { BACKEND_UNREACHABLE } from "../shared/messages";
import { sendJson } from "../shared/apiClient";
import type { EngineAction } from "@/wire/engines";

/**
 * Starts an install or uninstall that the owner has confirmed: the backend gives a short-lived token for exactly this
 * machine, engine and action, and the job is started with it. Gives the error to show, or null when the job started.
 */
export async function startEngineJob(machine: string, engine: string, action: EngineAction): Promise<string | null> {
  const confirmed = await post("/api/engines/confirm", { machine, engine, action });
  if (confirmed.error !== null) return confirmed.error;
  const started = await post("/api/engines/jobs", { machine, engine, action, token: confirmed.data.token });
  return started.error;
}

/** Asks the backend to stop a running job. Gives the error to show, or null when the request was accepted. */
export async function cancelEngineJob(id: string): Promise<string | null> {
  return (await post(`/api/engines/jobs/${encodeURIComponent(id)}/cancel`)).error;
}

async function post(path: string, body?: unknown): Promise<{ data: { token?: string }; error: string | null }> {
  try {
    const res = await sendJson(path, "POST", body);
    const data = await res.json().catch(() => ({}));
    return { data, error: res.ok ? null : (data?.error ?? `HTTP ${res.status}`) };
  } catch {
    return { data: {}, error: BACKEND_UNREACHABLE };
  }
}
