import { BACKEND_UNREACHABLE } from "@/components/shared/messages";
import type { FetchedModel } from "@/wire/config";
import { getResponse } from "../shared/apiClient";
import { BYTES_PER_GIB, BYTES_PER_MIB } from "@/components/shared/textFormat";

export function formatSize(bytes: number): string {
  if (bytes <= 0) return "";
  const gb = bytes / BYTES_PER_GIB;
  return gb >= 0.1 ? `${gb.toFixed(1)} GB` : `${Math.round(bytes / BYTES_PER_MIB)} MB`;
}

/** Accept an address, host:port or URL and normalize it to the model API base URL. */
export function normalizeNodeAddress(raw: string): string {
  let value = raw.trim();
  if (!value) return "";
  if (!/^https?:\/\//i.test(value)) value = `http://${value}`;
  try {
    const url = new URL(value);
    if (!url.port && url.protocol === "http:") url.port = "11434";
    const path = url.pathname.replace(/\/+$/, "");
    url.pathname = path.endsWith("/v1") ? path : `${path}/v1`;
    return url.toString().replace(/\/$/, "");
  } catch {
    return value;
  }
}

export async function fetchModels(url: string): Promise<{ models: FetchedModel[] } | { error: string }> {
  try {
    const res = await getResponse(`/api/fleet-config/models?url=${encodeURIComponent(url)}`);
    const data = await res.json();
    return res.ok ? { models: data.models ?? [] } : { error: data.error ?? "Could not reach that machine." };
  } catch {
    return { error: BACKEND_UNREACHABLE };
  }
}
