import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import type { FetchedModel } from "@/wire/config";
import { getResponse } from "../shared/apiClient";
import { addressForApi, apiOf } from "../shared/nodeApi";
import { BYTES_PER_GIB, BYTES_PER_MIB } from "@/components/shared/textFormat";

export function formatSize(bytes: number): string {
  if (bytes <= 0) return "";
  const gb = bytes / BYTES_PER_GIB;
  return gb >= 0.1 ? `${gb.toFixed(1)} GB` : `${Math.round(bytes / BYTES_PER_MIB)} MB`;
}

/** Accept an address, host:port or URL and normalize it to the model API base URL. */
export function normalizeNodeAddress(raw: string, api?: string | null): string {
  return addressForApi(raw, api);
}

/**
 * The models a machine lists. The engine is sent along when it is not Ollama, since an address alone cannot tell Junie Local
 * from Ollama (both serve /v1) and each lists its models in its own way.
 */
export async function fetchModels(url: string, api?: string | null): Promise<{ models: FetchedModel[] } | { error: string }> {
  const engine = apiOf(api);
  try {
    const res = await getResponse(`/api/fleet-config/models?url=${encodeURIComponent(url)}${engine === "ollama" ? "" : `&api=${engine}`}`);
    const data = await res.json();
    return res.ok ? { models: data.models ?? [] } : { error: data.error ?? "Could not reach that machine." };
  } catch {
    return { error: BACKEND_UNREACHABLE };
  }
}
