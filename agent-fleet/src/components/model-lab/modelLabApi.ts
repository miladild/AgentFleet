import { getResponse, sendJson } from "../shared/apiClient";
import type { ModelLabBase, ModelLabMachine, ModelLabVariant, ModelLabVariantRequest } from "@/wire/modelLab";

/** One call's result: the data, or the message to show. The message is the backend's own when it gave one. */
export type LabResult<T> = { ok: true; data: T } | { ok: false; message: string };

const ROOT = "/api/model-lab";

/** Sends one call to the model lab proxy and reads the answer: the data, or the backend's error message. */
async function call<T>(path: string, method: "GET" | "POST" | "DELETE", body?: unknown): Promise<LabResult<T>> {
  let response: Response;
  try {
    response = method === "GET" ? await getResponse(`${ROOT}${path}`, { cache: "no-store" }) : await sendJson(`${ROOT}${path}`, method, body);
  } catch {
    return { ok: false, message: "The request could not be sent. Check that the fleet is running." };
  }
  if (response.status === 204) return { ok: true, data: undefined as T };
  let payload: unknown = null;
  try {
    payload = await response.json();
  } catch {
    payload = null;
  }
  if (!response.ok) {
    const message = (payload as { error?: unknown } | null)?.error;
    return { ok: false, message: typeof message === "string" ? message : `The request failed with status ${response.status}.` };
  }
  return { ok: true, data: payload as T };
}

/** The text machines, each with the model it serves. */
export async function listMachines(): Promise<LabResult<ModelLabMachine[]>> {
  const result = await call<{ machines: ModelLabMachine[] }>("/machines", "GET");
  return result.ok ? { ok: true, data: result.data.machines } : result;
}

/** The models a machine has installed, by name. */
export async function listModels(node: string): Promise<LabResult<string[]>> {
  const result = await call<{ models: string[] }>(`/models?node=${encodeURIComponent(node)}`, "GET");
  return result.ok ? { ok: true, data: result.data.models } : result;
}

/** An installed model's system prompt, parameters, capabilities and settings table. */
export function readBase(node: string, model: string): Promise<LabResult<ModelLabBase>> {
  return call<ModelLabBase>(`/base?node=${encodeURIComponent(node)}&model=${encodeURIComponent(model)}`, "GET");
}

/** The variants the lab has made. */
export async function listVariants(): Promise<LabResult<ModelLabVariant[]>> {
  const result = await call<{ variants: ModelLabVariant[] }>("/variants", "GET");
  return result.ok ? { ok: true, data: result.data.variants } : result;
}

/** Makes a variant from an installed model. */
export function createVariant(request: ModelLabVariantRequest): Promise<LabResult<ModelLabVariant>> {
  return call<ModelLabVariant>("/variants", "POST", request);
}

/** Deletes a variant, from the machine and from the lab's records. */
export function deleteVariant(id: string): Promise<LabResult<void>> {
  return call<void>(`/variants/${encodeURIComponent(id)}`, "DELETE");
}
