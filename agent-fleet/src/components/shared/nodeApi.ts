/** The kind of server a machine entry points at; the backend's "api" setting. */
export type NodeApiKind = "ollama" | "magnitude" | "junie" | "strata" | "openai";

/** The engines the machine settings offer, in the order shown, with a short plain-words hint. */
export const NODE_APIS: ReadonlyArray<{ value: NodeApiKind; label: string; hint: string }> = [
  { value: "ollama", label: "Ollama", hint: "the fleet sets the context size, measures fit and can use the model lab" },
  { value: "magnitude", label: "Magnitude", hint: "runs the models Ollama downloaded, often faster on large prompts; sets its own context size" },
  { value: "junie", label: "Junie Local", hint: "serves its own model, one at a time, loaded on the first request; asks for a key; sets its own context size" },
  { value: "strata", label: "Strata", hint: "serves its own model, one at a time, loaded on the first request; its context size is set where it is started" },
  { value: "openai", label: "OpenAI-compatible", hint: "LM Studio, vLLM, llama.cpp; sets its own context size" },
];

/** The port each engine listens on by default. */
const DEFAULT_PORTS: Record<NodeApiKind, string> = { ollama: "11434", magnitude: "10100", junie: "19239", strata: "8080", openai: "11434" };

/** The API path each engine serves under. */
const API_PATHS: Record<NodeApiKind, string> = { ollama: "/v1", magnitude: "/inference/v1", junie: "/v1", strata: "/v1", openai: "/v1" };

/** The engine a node uses; a node with no setting, or an unknown one, is Ollama. */
export function apiOf(api?: string | null): NodeApiKind {
  const value = (api ?? "").trim().toLowerCase();
  return value === "magnitude" || value === "junie" || value === "strata" || value === "openai" ? value : "ollama";
}

/** True when the fleet can manage the model itself (context size, fit measurements, the model lab): Ollama only. */
export function isOllamaApi(api?: string | null): boolean {
  return apiOf(api) === "ollama";
}

/**
 * True for an engine that serves one model at a time, loads it on the first request for it and gives its memory back when idle
 * (Magnitude, Junie Local and Strata). Downloads and the small routing model stay with the Ollama beside it.
 */
export function holdsOneModel(api?: string | null): boolean {
  const kind = apiOf(api);
  return kind === "magnitude" || servesOwnModel(kind);
}

/** True for an engine that serves a model of its own (Junie Local and Strata), so a missing model is picked from its list, not downloaded through Ollama. */
export function servesOwnModel(api?: string | null): boolean {
  const kind = apiOf(api);
  return kind === "junie" || kind === "strata";
}

/** The engine's name as the machine settings show it. */
export function engineLabel(api?: string | null): string {
  const kind = apiOf(api);
  return NODE_APIS.find((engine) => engine.value === kind)?.label ?? kind;
}

/** An example address for the engine, shown in the empty address field. Junie Local listens on this computer only. */
export function exampleAddress(api?: string | null): string {
  const kind = apiOf(api);
  return `http://${kind === "junie" ? "127.0.0.1" : "host"}:${DEFAULT_PORTS[kind]}${API_PATHS[kind]}`;
}

/**
 * A machine address in the form the engine takes: a scheme, the engine's port when none is written, and its API path
 * (/v1, or /inference/v1 for Magnitude). Text that is not an address is returned as typed.
 */
export function addressForApi(raw: string, api?: string | null): string {
  let value = raw.trim();
  if (!value) return "";
  if (!/^https?:\/\//i.test(value)) value = `http://${value}`;
  const kind = apiOf(api);
  try {
    const url = new URL(value);
    if (!url.port && url.protocol === "http:") url.port = DEFAULT_PORTS[kind];
    const path = url.pathname.replace(/\/+$/, "");
    if (kind === "magnitude") url.pathname = API_PATHS.magnitude;
    else url.pathname = path.endsWith("/v1") ? path : `${path}/v1`;
    return url.toString().replace(/\/$/, "");
  } catch {
    return value;
  }
}

/**
 * Where Ollama itself listens on a machine: its own address, or for a Magnitude, Junie Local or Strata machine the Ollama beside it on the
 * same computer (port 11434). Downloads and the small routing model go there, since these engines serve one model at a time and
 * Magnitude runs the models Ollama downloads.
 */
export function ollamaAddressOf(url: string, api?: string | null): string {
  if (!holdsOneModel(api)) return url;
  try {
    const parsed = new URL(addressForApi(url, api));
    parsed.port = DEFAULT_PORTS.ollama;
    parsed.pathname = API_PATHS.ollama;
    return parsed.toString().replace(/\/$/, "");
  } catch {
    return url;
  }
}

/**
 * The address after switching engines: the path changes to the new engine's, and a port that was the old engine's default
 * becomes the new one's (11434 to 10100 and back), so the same computer is kept. A port the owner chose is kept.
 */
export function switchAddress(raw: string, from?: string | null, to?: string | null): string {
  const oldKind = apiOf(from);
  const newKind = apiOf(to);
  const normalized = addressForApi(raw, oldKind);
  if (!normalized) return "";
  try {
    const url = new URL(normalized);
    if (url.port === DEFAULT_PORTS[oldKind] || !url.port) url.port = DEFAULT_PORTS[newKind];
    url.pathname = API_PATHS[newKind];
    return url.toString().replace(/\/$/, "");
  } catch {
    return raw;
  }
}

/** What to do when an engine refuses the request because it asks for a key; nothing to set for an engine that asks for none. */
export function keyAdvice(api?: string | null): string {
  switch (apiOf(api)) {
    case "junie":
      return "Set FLEET_JUNIE_API_KEY for the fleet's backend, or give the machine the address on this computer (127.0.0.1 or localhost) and port in Junie Local's own settings, from which the fleet reads the key.";
    case "magnitude":
      return "Set FLEET_MAGNITUDE_API_KEY for the fleet's backend.";
    case "strata":
      return "Set FLEET_STRATA_API_KEY for the fleet's backend.";
    default:
      return "It asks for credentials, which the fleet does not send.";
  }
}
